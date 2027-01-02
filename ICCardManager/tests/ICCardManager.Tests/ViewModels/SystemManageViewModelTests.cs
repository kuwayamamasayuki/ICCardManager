using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using ICCardManager.Common;
using ICCardManager.Data;
using ICCardManager.Data.Repositories;
using ICCardManager.Dtos;
using ICCardManager.Infrastructure.Timing;
using ICCardManager.Models;
using ICCardManager.Services;
using ICCardManager.Tests.Infrastructure;
using ICCardManager.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace ICCardManager.Tests.ViewModels;

/// <summary>
/// SystemManageViewModelの単体テスト
/// </summary>
public class SystemManageViewModelTests : IDisposable
{
    private readonly DbContext _dbContext;
    private readonly Mock<ISettingsRepository> _settingsRepositoryMock;
    private readonly Mock<BackupService> _backupServiceMock;
    private readonly Mock<INavigationService> _navigationServiceMock;
    private readonly Mock<ICCardManager.Services.ISafeFileLauncher> _safeFileLauncherMock;
    private readonly Mock<IDatabaseInfo> _databaseInfoMock;
    private readonly Mock<IStaffAuthService> _staffAuthServiceMock;
    private readonly Mock<IBackupHealthService> _backupHealthServiceMock;
    private readonly Mock<IDialogService> _dialogServiceMock;
    private readonly SystemManageViewModel _viewModel;

    private const string TestDatabasePath = @"C:\ProgramData\ICCardManager\iccard.db";

    /// <summary>
    /// Issue #1793 のテストが使う一時バックアップ保存先（<see cref="Dispose"/> で削除する）
    /// </summary>
    private static readonly string TempBackupFolder =
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ICCardManagerTests_1793");

    public SystemManageViewModelTests()
    {
        _dbContext = new DbContext(":memory:");
        _dbContext.InitializeDatabase();
        _settingsRepositoryMock = new Mock<ISettingsRepository>();
        var loggerMock = new Mock<ILogger<BackupService>>();

        _backupServiceMock = new Mock<BackupService>(
            _dbContext,
            _settingsRepositoryMock.Object,
            loggerMock.Object);
        // Issue #2269: リストア元の検証（一時コピーへの取り込み）。既定は合格を返す（不合格のケースは個別テストで上書きする）。
        // 合格の結果はリストア元ごとに別のインスタンスにし、置き換えに渡されたのがどのリストア元の結果かを表明できるようにする
        _backupServiceMock
            .Setup(s => s.PrepareRestoreSourceAsync(It.IsAny<string>()))
            .ReturnsAsync((string path) => PreparedFor(path));
        // Issue #2531: リストア前バックアップの保存先。既定は「設定したフォルダーが使える」
        _backupServiceMock
            .Setup(s => s.ResolveBackupFolderDetailAsync())
            .ReturnsAsync(new BackupFolderResolution { EffectiveFolderPath = TempBackupFolder, ConfiguredFolderPath = TempBackupFolder });
        _navigationServiceMock = new Mock<INavigationService>();

        // OperationLogger (Issue #1302): 実DB + 実Context でログ書き込みを副作用として許容
        var operationLogRepository = new OperationLogRepository(_dbContext);
        var operatorContext = new CurrentOperatorContext(new SystemClock());
        var operationLogger = new OperationLogger(operationLogRepository, operatorContext);

        _safeFileLauncherMock = new Mock<ICCardManager.Services.ISafeFileLauncher>();
        _safeFileLauncherMock.Setup(l => l.LaunchFolder(It.IsAny<string>()))
            .Returns(ICCardManager.Services.SafeFileLaunchResult.Ok());

        // データベース情報（Issue #1686）: 既定はローカルモード・読み書き可能
        _databaseInfoMock = new Mock<IDatabaseInfo>();
        _databaseInfoMock.SetupGet(d => d.DatabasePath).Returns(TestDatabasePath);
        _databaseInfoMock.SetupGet(d => d.IsSharedMode).Returns(false);
        _databaseInfoMock.Setup(d => d.CheckConnection()).Returns(true);
        _databaseInfoMock.Setup(d => d.CheckWritable()).Returns(true);

        // Issue #1705: リストアは職員認証を必須とする。既定は認証成功を返す
        // （個別テストで null=キャンセルへ上書きする）。
        _staffAuthServiceMock = new Mock<IStaffAuthService>();
        _staffAuthServiceMock
            .Setup(a => a.RequestAuthenticationAsync(It.IsAny<string>()))
            .ReturnsAsync(new StaffAuthResult { Idm = "0123456789ABCDEF", StaffName = "テスト職員" });

        // Issue #1689: バックアップ健全性。既定は「記録なし」を返し、
        // 健全性表示のテストは個別に GetHealthAsync を上書きする。
        _backupHealthServiceMock = new Mock<IBackupHealthService>();
        _backupHealthServiceMock
            .Setup(s => s.GetHealthAsync())
            .ReturnsAsync(new BackupHealthInfo
            {
                RetentionDays = AppConstants.BackupRetentionDays,
                MaxManualGenerations = AppConstants.MaxManualBackupGenerations
            });

        // Issue #1793: リストア前バックアップ失敗時の続行確認を MessageBox 直呼びから
        // IDialogService へ移した。既定は「続行しない」（＝リストアを実行しない安全側）を返す。
        // 続行するケースは個別テストで上書きする。
        _dialogServiceMock = new Mock<IDialogService>();
        _dialogServiceMock
            .Setup(d => d.ShowWarningConfirmation(It.IsAny<string>(), It.IsAny<string>()))
            .Returns(false);

        _viewModel = new SystemManageViewModel(
            _backupServiceMock.Object,
            _settingsRepositoryMock.Object,
            _navigationServiceMock.Object,
            operationLogger,
            _safeFileLauncherMock.Object,
            _databaseInfoMock.Object,
            _staffAuthServiceMock.Object,
            _backupHealthServiceMock.Object,
            _dialogServiceMock.Object);
    }

    /// <summary>
    /// 共有モード設定の IDatabaseInfo を持つ ViewModel を生成（Issue #1686 のモード表示テスト用）
    /// </summary>
    private SystemManageViewModel CreateViewModelWithSharedMode(string databasePath)
    {
        var sharedInfoMock = new Mock<IDatabaseInfo>();
        sharedInfoMock.SetupGet(d => d.DatabasePath).Returns(databasePath);
        sharedInfoMock.SetupGet(d => d.IsSharedMode).Returns(true);

        var operationLogRepository = new OperationLogRepository(_dbContext);
        var operatorContext = new CurrentOperatorContext(new SystemClock());
        var operationLogger = new OperationLogger(operationLogRepository, operatorContext);

        return new SystemManageViewModel(
            _backupServiceMock.Object,
            _settingsRepositoryMock.Object,
            _navigationServiceMock.Object,
            operationLogger,
            _safeFileLauncherMock.Object,
            sharedInfoMock.Object,
            _staffAuthServiceMock.Object,
            _backupHealthServiceMock.Object,
            _dialogServiceMock.Object);
    }

    public void Dispose()
    {
        _dbContext?.Dispose();

        // Issue #1793 のテストが作る一時フォルダを後始末する
        // （作成だけして消さないと、テスト実行のたびに %TEMP% に残り続ける）
        try
        {
            if (System.IO.Directory.Exists(TempBackupFolder))
            {
                System.IO.Directory.Delete(TempBackupFolder, recursive: true);
            }
        }
        catch (System.IO.IOException)
        {
            // 後始末の失敗はテスト結果に影響させない
        }
    }

    #region 初期状態テスト

    [Fact]
    public void 初期状態でBackupFilesが空であること()
    {
        _viewModel.BackupFiles.Should().BeEmpty();
    }

    [Fact]
    public void 初期状態でSelectedBackupがnullであること()
    {
        _viewModel.SelectedBackup.Should().BeNull();
    }

    [Fact]
    public void 初期状態でStatusMessageが空文字であること()
    {
        _viewModel.StatusMessage.Should().BeEmpty();
    }

    [Fact]
    public void 初期状態でIsStatusErrorがfalseであること()
    {
        _viewModel.IsStatusError.Should().BeFalse();
    }

    [Fact]
    public void 初期状態でHasSelectedBackupがfalseであること()
    {
        _viewModel.HasSelectedBackup.Should().BeFalse();
    }

    #endregion

    #region リストア認証テスト（Issue #1705）

    [Fact]
    public async Task RestoreAsync_認証がキャンセルされた場合_リストアを実行しない()
    {
        // Arrange: バックアップを選択済みだが、職員認証はキャンセル（null）される
        _viewModel.SelectedBackup = new BackupFileInfo
        {
            FileName = "backup_20260101.db",
            FilePath = @"C:\backup\backup_20260101.db",
        };
        _staffAuthServiceMock
            .Setup(a => a.RequestAuthenticationAsync(It.IsAny<string>()))
            .ReturnsAsync((StaffAuthResult?)null);

        // Act
        await _viewModel.RestoreAsync();

        // Assert: 認証がなければ DB は一切上書きされない（破壊的操作の認可ゲート）
        _backupServiceMock.Verify(b => b.RestoreFromPreparedSourceAsync(It.IsAny<RestoreSourceValidationResult>()), Times.Never);
        _backupServiceMock.Verify(b => b.RestoreFromPreparedSource(It.IsAny<RestoreSourceValidationResult>()), Times.Never);
        _backupServiceMock.Verify(b => b.RestoreFromBackup(It.IsAny<string>()), Times.Never);
        _viewModel.StatusMessage.Should().Contain("職員認証");
    }

    /// <summary>
    /// Issue #1809: リストアの実行は非同期版（Task.Run でバックグラウンドへオフロード）経由で行うこと。
    /// 同期版を UI スレッドから呼ぶと、内部の <c>DbContext.SuspendConnections()</c>（セマフォ同期取得）が
    /// UI スレッドガードで拒否され、リストアが常に「失敗」になる。
    /// Issue #2269 で置き換えの API が <c>RestoreFromBackupAsync</c> から、検証に合格した一時コピーを受け取る
    /// <c>RestoreFromPreparedSourceAsync</c> へ変わった（同期版 2 つをどちらも呼ばないことを表明する）。
    /// </summary>
    [Fact]
    public async Task RestoreAsync_リストアの実行は非同期版RestoreFromPreparedSourceAsync経由で行うこと()
    {
        // Arrange: 認証成功（既定）・確認ダイアログ承諾・リストア前バックアップ成功で実行まで到達させる
        const string backupPath = "/backups/backup_20260601_090000.db";
        _viewModel.SelectedBackup = new BackupFileInfo
        {
            FileName = "backup_20260601_090000.db",
            FilePath = backupPath,
            CreatedAt = DateTime.Now
        };
        System.IO.Directory.CreateDirectory(TempBackupFolder);
        _settingsRepositoryMock.Setup(r => r.GetAppSettingsAsync())
            .ReturnsAsync(new AppSettings { BackupPath = TempBackupFolder });
        _backupServiceMock.Setup(s => s.CreateBackupAsync(It.IsAny<string>())).ReturnsAsync(true);
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync())
            .ReturnsAsync(Enumerable.Empty<BackupFileInfo>());
        _dialogServiceMock
            .Setup(d => d.ShowWarningConfirmation(It.IsAny<string>(), It.Is<string>(t => t == "リストアの確認")))
            .Returns(true);
        // 成功にすると完了 MessageBox（実モーダル）へ進むため、失敗を返して呼び出し経路だけを検証する
        _backupServiceMock.Setup(s => s.RestoreFromPreparedSourceAsync(It.IsAny<RestoreSourceValidationResult>())).ReturnsAsync(false);

        // Act
        await _viewModel.RestoreAsync();

        // Assert
        _backupServiceMock.Verify(b => b.RestoreFromPreparedSourceAsync(It.Is<RestoreSourceValidationResult>(r => r.StagedCopyPath == StagedPathFor(backupPath))), Times.Once,
            "UI スレッドからのリストアは Task.Run でオフロードする非同期版を使うべき");
        _backupServiceMock.Verify(b => b.RestoreFromPreparedSource(It.IsAny<RestoreSourceValidationResult>()), Times.Never,
            "同期版は UI スレッドガードに抵触するため ViewModel から直接呼ばない");
        _backupServiceMock.Verify(b => b.RestoreFromBackup(It.IsAny<string>()), Times.Never,
            "同期版は UI スレッドガードに抵触するため ViewModel から直接呼ばない");
        _viewModel.StatusMessage.Should().Contain("リストアに失敗しました");
    }

    [Fact]
    public async Task RestoreAsync_認証が要求されること()
    {
        // Arrange: バックアップを選択済み・認証キャンセルで確認ダイアログ前に停止させる
        _viewModel.SelectedBackup = new BackupFileInfo
        {
            FileName = "backup_20260101.db",
            FilePath = @"C:\backup\backup_20260101.db",
        };
        _staffAuthServiceMock
            .Setup(a => a.RequestAuthenticationAsync(It.IsAny<string>()))
            .ReturnsAsync((StaffAuthResult?)null);

        // Act
        await _viewModel.RestoreAsync();

        // Assert: リストア操作名で認証が要求される
        _staffAuthServiceMock.Verify(
            a => a.RequestAuthenticationAsync(It.Is<string>(s => s.Contains("リストア"))),
            Times.Once);
    }

    [Fact]
    public async Task RestoreAsync_バックアップ未選択の場合_認証を要求しない()
    {
        // Arrange: 何も選択していない
        _viewModel.SelectedBackup = null;

        // Act
        await _viewModel.RestoreAsync();

        // Assert: 選択ガードで早期 return するため認証は要求されない
        _staffAuthServiceMock.Verify(
            a => a.RequestAuthenticationAsync(It.IsAny<string>()),
            Times.Never);
        _viewModel.StatusMessage.Should().Contain("選択してください");
    }

    [Fact]
    public void 初期状態でLastBackupFileが空文字であること()
    {
        _viewModel.LastBackupFile.Should().BeEmpty();
    }

    #endregion

    #region LoadBackupsAsync テスト

    [Fact]
    public async Task LoadBackupsAsync_バックアップファイルがある場合にBackupFilesに追加されること()
    {
        // Arrange
        var backupFiles = new List<BackupFileInfo>
        {
            new BackupFileInfo { FileName = "backup_001.db", FilePath = "/backups/backup_001.db", CreatedAt = DateTime.Now.AddDays(-2), FileSize = 1024 },
            new BackupFileInfo { FileName = "backup_002.db", FilePath = "/backups/backup_002.db", CreatedAt = DateTime.Now.AddDays(-1), FileSize = 2048 },
            new BackupFileInfo { FileName = "backup_003.db", FilePath = "/backups/backup_003.db", CreatedAt = DateTime.Now, FileSize = 3072 },
        };
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync())
            .ReturnsAsync(backupFiles);

        // Act
        await _viewModel.LoadBackupsAsync();

        // Assert
        _viewModel.BackupFiles.Should().HaveCount(3);
        _viewModel.StatusMessage.Should().Contain("3件");
        _viewModel.IsStatusError.Should().BeFalse();
    }

    [Fact]
    public async Task LoadBackupsAsync_バックアップファイルがない場合にメッセージが表示されること()
    {
        // Arrange
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync())
            .ReturnsAsync(Enumerable.Empty<BackupFileInfo>());

        // Act
        await _viewModel.LoadBackupsAsync();

        // Assert
        _viewModel.BackupFiles.Should().BeEmpty();
        _viewModel.StatusMessage.Should().Contain("見つかりません");
        _viewModel.IsStatusError.Should().BeFalse();
    }

    [Fact]
    public async Task LoadBackupsAsync_例外発生時にエラーメッセージが表示されること()
    {
        // Arrange
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync())
            .ThrowsAsync(new Exception("disk error"));

        // Act
        await _viewModel.LoadBackupsAsync();

        // Assert
        // Issue #1614: 生の ex.Message（"disk error"）を UI に漏らさず、
        // 「何が／なぜ／どうすれば」を満たす文言を表示する。技術的詳細はログのみに記録。
        _viewModel.StatusMessage.Should().Contain("失敗しました");
        _viewModel.StatusMessage.Should().NotContain("disk error", "技術的詳細はログのみに記録する");
        _viewModel.StatusMessage.Should().MatchRegex("してください。?$|連絡してください。?$",
            "行動指示で終わるべき");
        _viewModel.IsStatusError.Should().BeTrue();
    }

    [Fact]
    public async Task LoadBackupsAsync_2回呼び出しで前回の結果がクリアされること()
    {
        // Arrange - 1回目: 3件
        var firstBatch = new List<BackupFileInfo>
        {
            new BackupFileInfo { FileName = "a.db", FilePath = "/a.db", CreatedAt = DateTime.Now },
            new BackupFileInfo { FileName = "b.db", FilePath = "/b.db", CreatedAt = DateTime.Now },
            new BackupFileInfo { FileName = "c.db", FilePath = "/c.db", CreatedAt = DateTime.Now },
        };
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync())
            .ReturnsAsync(firstBatch);

        await _viewModel.LoadBackupsAsync();
        _viewModel.BackupFiles.Should().HaveCount(3);

        // Arrange - 2回目: 1件
        var secondBatch = new List<BackupFileInfo>
        {
            new BackupFileInfo { FileName = "d.db", FilePath = "/d.db", CreatedAt = DateTime.Now },
        };
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync())
            .ReturnsAsync(secondBatch);

        // Act
        await _viewModel.LoadBackupsAsync();

        // Assert - 前回の3件がクリアされ、新しい1件のみ
        _viewModel.BackupFiles.Should().HaveCount(1);
        _viewModel.BackupFiles[0].FileName.Should().Be("d.db");
    }

    [Fact]
    public async Task LoadBackupsAsync_成功時にIsStatusErrorがfalseであること()
    {
        // Arrange
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync())
            .ReturnsAsync(new[] { new BackupFileInfo { FileName = "a.db", FilePath = "/a.db", CreatedAt = DateTime.Now } });

        // Act
        await _viewModel.LoadBackupsAsync();

        // Assert
        _viewModel.IsStatusError.Should().BeFalse();
    }

    #endregion

    #region CreateBackupCoreAsync テスト (Issue #1417)

    [Fact]
    public async Task CreateBackupCoreAsync_成功時にStatusMessageが完了通知のまま件数表示で上書きされないこと()
    {
        // Arrange: バックアップ成功 + 既存3件 → LoadBackupsInternalAsync(false) が件数を上書きしない経路の検証
        const string backupPath = "/backups/backup_manual_20260501_120000.db";
        _backupServiceMock.Setup(s => s.CreateManualBackupAsync(backupPath)).ReturnsAsync(true);
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync())
            .ReturnsAsync(new List<BackupFileInfo>
            {
                new BackupFileInfo { FileName = "old1.db", FilePath = "/backups/old1.db", CreatedAt = DateTime.Now.AddDays(-1) },
                new BackupFileInfo { FileName = "old2.db", FilePath = "/backups/old2.db", CreatedAt = DateTime.Now.AddDays(-2) },
                new BackupFileInfo { FileName = "old3.db", FilePath = "/backups/old3.db", CreatedAt = DateTime.Now },
            });

        // Act
        await _viewModel.CreateBackupCoreAsync(backupPath);

        // Assert: Issue #1417 のバグ - 完了メッセージが LoadBackupsAsync の件数表示で上書きされる挙動の回帰防止
        _viewModel.StatusMessage.Should().StartWith("バックアップを作成しました:");
        _viewModel.StatusMessage.Should().Contain("backup_manual_20260501_120000.db");
        _viewModel.StatusMessage.Should().NotContain("件のバックアップが見つかりました");
        _viewModel.IsStatusError.Should().BeFalse();
    }

    [Fact]
    public async Task CreateBackupCoreAsync_成功時にLastBackupFileが指定パスに更新されること()
    {
        // Arrange
        const string backupPath = "/backups/manual.db";
        _backupServiceMock.Setup(s => s.CreateManualBackupAsync(backupPath)).ReturnsAsync(true);
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync())
            .ReturnsAsync(Enumerable.Empty<BackupFileInfo>());

        // Act
        await _viewModel.CreateBackupCoreAsync(backupPath);

        // Assert
        _viewModel.LastBackupFile.Should().Be(backupPath);
    }

    [Fact]
    public async Task CreateBackupCoreAsync_成功時にBackupFilesが更新されること()
    {
        // Arrange: バックアップ成功時は内部で LoadBackupsInternalAsync が呼ばれ、一覧が更新される
        const string backupPath = "/backups/manual.db";
        var refreshedList = new List<BackupFileInfo>
        {
            new BackupFileInfo { FileName = "manual.db", FilePath = backupPath, CreatedAt = DateTime.Now },
        };
        _backupServiceMock.Setup(s => s.CreateManualBackupAsync(backupPath)).ReturnsAsync(true);
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync()).ReturnsAsync(refreshedList);

        // Act
        await _viewModel.CreateBackupCoreAsync(backupPath);

        // Assert
        _viewModel.BackupFiles.Should().HaveCount(1);
        _viewModel.BackupFiles.Single().FilePath.Should().Be(backupPath);
    }

    [Fact]
    public async Task CreateBackupCoreAsync_BackupServiceがfalseを返すとき失敗メッセージが表示されること()
    {
        // Arrange
        const string backupPath = "/backups/manual.db";
        _backupServiceMock.Setup(s => s.CreateManualBackupAsync(backupPath)).ReturnsAsync(false);

        // Act
        await _viewModel.CreateBackupCoreAsync(backupPath);

        // Assert
        // Issue #1614: メッセージ品質ガイドライン（何が／なぜ／どうすれば）準拠の文言に改善。
        // 完全一致ではなく「何が」キーワード＋行動指示で終わる品質基準で検証する。
        _viewModel.StatusMessage.Should().StartWith("バックアップの作成に失敗しました", "何が: 作成失敗");
        _viewModel.StatusMessage.Should().MatchRegex("してください。?$",
            "どうすれば: 行動指示で終わるべき");
        _viewModel.StatusMessage.Length.Should().BeGreaterThanOrEqualTo(20,
            "3要素を含む十分な説明であるべき");
        _viewModel.IsStatusError.Should().BeTrue();
        _viewModel.LastBackupFile.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateBackupCoreAsync_例外発生時に例外文言を漏らさず品質基準を満たすメッセージが表示されること()
    {
        // Arrange
        const string backupPath = "/backups/manual.db";
        _backupServiceMock.Setup(s => s.CreateManualBackupAsync(backupPath))
            .ThrowsAsync(new Exception("disk full"));

        // Act
        await _viewModel.CreateBackupCoreAsync(backupPath);

        // Assert
        // Issue #1614: 生の ex.Message（"disk full"）を UI に漏らさない。技術的詳細はログのみ。
        _viewModel.StatusMessage.Should().Contain("失敗");
        _viewModel.StatusMessage.Should().NotContain("disk full", "技術的詳細はログのみに記録する");
        _viewModel.StatusMessage.Should().MatchRegex("してください。?$|連絡してください。?$",
            "行動指示で終わるべき");
        _viewModel.IsStatusError.Should().BeTrue();
    }

    /// <summary>
    /// Issue #2304: 手動バックアップは成功日時を記録する経路（CreateManualBackupAsync）で作る。
    /// 記録しない CreateBackupAsync を通すと、BackupStale 警告が案内どおりに実行しても消えない。
    /// 記録そのものは BackupServiceManualBackupRecordingTests が実 DB で表明する。
    /// </summary>
    [Fact]
    public async Task CreateBackupCoreAsync_手動バックアップは成功日時を記録する経路で作ること()
    {
        // Arrange
        const string backupPath = "/backups/backup_manual_20261020_093000.db";
        _backupServiceMock.Setup(s => s.CreateManualBackupAsync(backupPath)).ReturnsAsync(true);
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync())
            .ReturnsAsync(Enumerable.Empty<BackupFileInfo>());

        // Act
        await _viewModel.CreateBackupCoreAsync(backupPath);

        // Assert
        _backupServiceMock.Verify(s => s.CreateManualBackupAsync(backupPath), Times.Once);
        _backupServiceMock.Verify(s => s.CreateBackupAsync(It.IsAny<string>()), Times.Never,
            "記録しない経路で手動バックアップを作ってはならない");
        _viewModel.StatusMessage.Should().Be("バックアップを作成しました: backup_manual_20261020_093000.db");
    }

    #endregion

    #region LoadBackupsInternalAsync テスト (Issue #1417)

    [Fact]
    public async Task LoadBackupsInternalAsync_announceCountがfalseの場合に件数表示でStatusMessageを上書きしないこと()
    {
        // Arrange: バックアップ成功直後の状態を再現し、その後の LoadBackupsInternalAsync(false) で上書きされないことを検証
        var backupFiles = new List<BackupFileInfo>
        {
            new BackupFileInfo { FileName = "a.db", FilePath = "/a.db", CreatedAt = DateTime.Now },
            new BackupFileInfo { FileName = "b.db", FilePath = "/b.db", CreatedAt = DateTime.Now },
        };
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync()).ReturnsAsync(backupFiles);
        _backupServiceMock.Setup(s => s.CreateManualBackupAsync(It.IsAny<string>())).ReturnsAsync(true);
        await _viewModel.CreateBackupCoreAsync("/backups/test.db");

        var statusBeforeReload = _viewModel.StatusMessage;
        statusBeforeReload.Should().StartWith("バックアップを作成しました:");

        // Act: 件数告知なしで再読込
        await _viewModel.LoadBackupsInternalAsync(announceCount: false);

        // Assert: 一覧は更新されているが StatusMessage は上書きされていない
        _viewModel.BackupFiles.Should().HaveCount(2);
        _viewModel.StatusMessage.Should().Be(statusBeforeReload);
    }

    [Fact]
    public async Task LoadBackupsInternalAsync_announceCountがtrueの場合は従来通り件数表示すること()
    {
        // Arrange
        var backupFiles = new List<BackupFileInfo>
        {
            new BackupFileInfo { FileName = "a.db", FilePath = "/a.db", CreatedAt = DateTime.Now },
        };
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync()).ReturnsAsync(backupFiles);

        // Act
        await _viewModel.LoadBackupsInternalAsync(announceCount: true);

        // Assert
        _viewModel.StatusMessage.Should().Contain("1件");
        _viewModel.IsStatusError.Should().BeFalse();
    }

    #endregion

    #region HasSelectedBackup テスト

    [Fact]
    public void HasSelectedBackup_SelectedBackupが設定された場合trueであること()
    {
        // Arrange & Act
        _viewModel.SelectedBackup = new BackupFileInfo
        {
            FileName = "backup_test.db",
            FilePath = "/backups/backup_test.db",
            CreatedAt = DateTime.Now
        };

        // Assert
        _viewModel.HasSelectedBackup.Should().BeTrue();
    }

    [Fact]
    public void HasSelectedBackup_SelectedBackupをnullに戻すとfalseになること()
    {
        // Arrange
        _viewModel.SelectedBackup = new BackupFileInfo { FileName = "test.db", FilePath = "/test.db", CreatedAt = DateTime.Now };
        _viewModel.HasSelectedBackup.Should().BeTrue();

        // Act
        _viewModel.SelectedBackup = null;

        // Assert
        _viewModel.HasSelectedBackup.Should().BeFalse();
    }

    #endregion

    #region OnSelectedBackupChanged テスト

    [Fact]
    public void OnSelectedBackupChanged_HasSelectedBackupのPropertyChangedが発火すること()
    {
        // Arrange
        var changedProperties = new List<string>();
        _viewModel.PropertyChanged += (_, e) => changedProperties.Add(e.PropertyName);

        // Act
        _viewModel.SelectedBackup = new BackupFileInfo
        {
            FileName = "backup.db",
            FilePath = "/backups/backup.db",
            CreatedAt = DateTime.Now
        };

        // Assert
        changedProperties.Should().Contain("HasSelectedBackup");
        changedProperties.Should().Contain("SelectedBackup");
    }

    #endregion

    #region IsBusy 遷移テスト

    [Fact]
    public async Task LoadBackupsAsync_処理中にIsBusyがtrueになり完了後にfalseに戻ること()
    {
        // Arrange
        var busyStates = new List<bool>();
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(_viewModel.IsBusy))
            {
                busyStates.Add(_viewModel.IsBusy);
            }
        };

        _backupServiceMock.Setup(s => s.GetBackupFilesAsync())
            .ReturnsAsync(Enumerable.Empty<BackupFileInfo>());

        // Act
        await _viewModel.LoadBackupsAsync();

        // Assert - true（開始）→ false（終了）の順にIsBusyが遷移
        busyStates.Should().HaveCountGreaterOrEqualTo(2);
        busyStates.First().Should().BeTrue();
        busyStates.Last().Should().BeFalse();
    }

    #endregion

    #region OpenBackupFolder（Issue #1465）

    [Fact]
    public void OpenBackupFolder_バックアップ無し_エラー表示()
    {
        _viewModel.OpenBackupFolderCommand.Execute(null);

        _viewModel.IsStatusError.Should().BeTrue();
        _viewModel.StatusMessage.Should().Contain("バックアップ");
        _safeFileLauncherMock.Verify(l => l.LaunchFolder(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void OpenBackupFolder_バックアップ有り_ISafeFileLauncherへ親フォルダで委譲()
    {
        _viewModel.BackupFiles.Add(new BackupFileInfo
        {
            FileName = "backup_001.db",
            FilePath = "C:\\backups\\backup_001.db",
            CreatedAt = DateTime.Now,
            FileSize = 1024
        });

        _viewModel.OpenBackupFolderCommand.Execute(null);

        _safeFileLauncherMock.Verify(l => l.LaunchFolder("C:\\backups"), Times.Once);
    }

    [Fact]
    public void OpenBackupFolder_launcherが失敗を返した場合_エラー表示()
    {
        _viewModel.BackupFiles.Add(new BackupFileInfo
        {
            FileName = "backup_001.db",
            FilePath = "C:\\backups\\backup_001.db",
            CreatedAt = DateTime.Now,
            FileSize = 1024
        });
        _safeFileLauncherMock.Setup(l => l.LaunchFolder(It.IsAny<string>()))
            .Returns(ICCardManager.Services.SafeFileLaunchResult.Fail("フォルダが見つかりません"));

        _viewModel.OpenBackupFolderCommand.Execute(null);

        _viewModel.IsStatusError.Should().BeTrue();
        _viewModel.StatusMessage.Should().Contain("見つかりません");
    }

    #endregion

    #region データベース情報の常設表示・接続テスト（Issue #1686）

    [Fact]
    public void DatabasePathDisplay_使用中のDBパスを返すこと()
    {
        _viewModel.DatabasePathDisplay.Should().Be(TestDatabasePath);
    }

    [Fact]
    public void ローカルモード時_モード表示がローカルモードであること()
    {
        _viewModel.DatabaseModeText.Should().Contain("ローカルモード");
        _viewModel.DatabaseModeIcon.Should().Be("💻");
    }

    [Fact]
    public void 共有モード時_モード表示が共有モードであること()
    {
        var sharedViewModel = CreateViewModelWithSharedMode(@"\\server\share\iccard.db");

        sharedViewModel.DatabasePathDisplay.Should().Be(@"\\server\share\iccard.db");
        sharedViewModel.DatabaseModeText.Should().Contain("共有モード");
        sharedViewModel.DatabaseModeIcon.Should().Be("🔗");
    }

    // Issue #1690: 「接続をテスト」（DBのみ）は接続診断へ統合された。
    // 到達性・書込権限の判定と3要素メッセージの検証は ConnectionDiagnosticsServiceTests
    // （DatabaseReachability_* / DatabaseWritable_* / AllProblemItems_SatisfyErrorMessageQualityCriteria）へ、
    // 実行中の IsBusy 遷移は ConnectionDiagnosticsViewModelTests へ移管している。
    // 本クラスに残すのは「F6 から診断ダイアログへ到達できること」のみ。
    [Fact]
    public void 接続診断_コマンド実行でダイアログを開くこと()
    {
        _viewModel.OpenConnectionDiagnostics();

        _navigationServiceMock.Verify(
            n => n.ShowDialog<ICCardManager.Views.Dialogs.ConnectionDiagnosticsDialog>(null),
            Times.Once);
    }

    #endregion

    #region バックアップ健全性表示テスト（Issue #1689）

    private void SetupHealth(BackupHealthInfo health) =>
        _backupHealthServiceMock.Setup(s => s.GetHealthAsync()).ReturnsAsync(health);

    [Fact]
    public async Task バックアップ状況_最終成功日時と経過日数が表示されること()
    {
        SetupHealth(new BackupHealthInfo { LastSuccessAt = DateTime.Now.Date.AddDays(-3).AddHours(8) });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.LastBackupSuccessText.Should().Contain("最終成功:");
        _viewModel.LastBackupSuccessText.Should().Contain("3日前");
    }

    [Theory]
    [InlineData(0, "本日")]
    [InlineData(1, "昨日")]
    [InlineData(5, "5日前")]
    public async Task バックアップ状況_経過日数が自然な日本語で表示されること(int daysAgo, string expected)
    {
        SetupHealth(new BackupHealthInfo { LastSuccessAt = DateTime.Now.Date.AddDays(-daysAgo).AddHours(8) });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.LastBackupSuccessText.Should().Contain(expected);
    }

    [Fact]
    public async Task バックアップ状況_記録がない場合は記録なしと表示されること()
    {
        // 「-」だけだと故障と誤読されるため、次にいつ表示されるかまで案内する
        SetupHealth(new BackupHealthInfo { LastSuccessAt = null });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.LastBackupSuccessText.Should().Contain("記録なし");
        _viewModel.IsBackupStale.Should().BeFalse("判断材料がない状態は警告扱いにしない");
    }

    [Fact]
    public async Task バックアップ状況_しきい値を超えると警告状態になること()
    {
        SetupHealth(new BackupHealthInfo
        {
            LastSuccessAt = DateTime.Now.Date.AddDays(-(AppConstants.BackupStaleWarningDays + 1))
        });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.IsBackupStale.Should().BeTrue();
        // 色だけでなくアイコンでも状態を伝える（UI/UX原則）
        _viewModel.BackupHealthIcon.Should().Be("⚠");
    }

    /// <summary>
    /// Issue #2104: 経過日数がしきい値ちょうどなら、まだ警告しないこと（「超えて」経過したら警告）。
    /// </summary>
    /// <remarks>
    /// しきい値 + 1 日と 0 日しか見ていないと、判定の <c>&gt;</c> を <c>&gt;=</c> に変えても緑になる。
    /// メイン画面の <c>WarningType.BackupStale</c> と同じ境界（business-logic.md「超えて経過すると」）。
    /// </remarks>
    [Fact]
    public async Task バックアップ状況_経過日数がしきい値ちょうどなら警告しないこと()
    {
        SetupHealth(new BackupHealthInfo
        {
            LastSuccessAt = DateTime.Now.Date.AddDays(-AppConstants.BackupStaleWarningDays)
        });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.IsBackupStale.Should().BeFalse(
            $"{AppConstants.BackupStaleWarningDays}日ちょうどは「超えて」いないので警告しないこと");
        _viewModel.BackupHealthIcon.Should().Be("✔");
    }

    [Fact]
    public async Task バックアップ状況_しきい値内なら正常アイコンになること()
    {
        SetupHealth(new BackupHealthInfo { LastSuccessAt = DateTime.Now.Date });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.IsBackupStale.Should().BeFalse();
        _viewModel.BackupHealthIcon.Should().Be("✔");
    }

    [Fact]
    public async Task バックアップ状況_世代数が保持ルールとともに表示されること()
    {
        // Issue #1813: 上限を単一の件数で示すと、共有モードで 1 日に何世代も生まれる実態と
        // 表示が食い違う。現存件数と保持ルール（自動＝日数 / 手動＝件数）の両方を示す。
        SetupHealth(new BackupHealthInfo
        {
            GenerationCount = 12,
            RetentionDays = 30,
            MaxManualGenerations = 10
        });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.BackupGenerationText.Should().Be("保持世代: 12件（自動: 直近30日分 / 手動: 最新10件）");
    }

    [Fact]
    public async Task バックアップ状況_空き容量が単位付きで表示されること()
    {
        SetupHealth(new BackupHealthInfo { FreeSpaceBytes = 1024L * 1024 * 1024 * 5 });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.BackupFreeSpaceText.Should().Be("保存先の空き容量: 5.0 GB");
    }

    [Fact]
    public async Task バックアップ状況_空き容量が取得できない場合は不明と表示されること()
    {
        SetupHealth(new BackupHealthInfo { FreeSpaceBytes = null });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.BackupFreeSpaceText.Should().Contain("不明");
    }

    [Fact]
    public async Task バックアップ状況_保存先フォルダが表示されること()
    {
        SetupHealth(new BackupHealthInfo { BackupFolderPath = @"\\fileserver\iccard\backup" });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.BackupFolderText.Should().Be(@"保存先: \\fileserver\iccard\backup");
    }

    /// <summary>
    /// Issue #1924: 設定した保存先が使えず既定パスへ退避したとき、
    /// 「何が／なぜ／どうすれば」の3要素で案内すること。
    /// </summary>
    [Fact]
    public async Task バックアップ状況_保存先が既定へ退避したとき3要素で案内されること()
    {
        SetupHealth(new BackupHealthInfo
        {
            BackupFolderPath = @"C:\ProgramData\ICCardManager\backup",
            ConfiguredFolderPath = @"\\fileserver\iccard\backup",
            BackupFolderFallbackReason = "ネットワーク共有に到達できません。"
        });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.IsBackupFolderFallback.Should().BeTrue();
        // 何が: 設定した保存先を名指しする
        _viewModel.BackupFolderFallbackText.Should().Contain(@"\\fileserver\iccard\backup");
        // なぜ: 検証が返した理由をそのまま載せる（丸めると原因へ到達できない）
        _viewModel.BackupFolderFallbackText.Should().Contain("到達できません");
        // どうすれば: 行動指示で終わる
        _viewModel.BackupFolderFallbackText.Should().Contain("設定画面（F5）");
        _viewModel.BackupFolderFallbackText.Should().EndWith("してください。");
    }

    /// <summary>
    /// Issue #1924 の対: 退避していないときは案内を出さないこと。
    /// </summary>
    /// <remarks>
    /// 対の表明が無いと、常に案内を出す実装でも上のテストが緑になる。
    /// </remarks>
    [Fact]
    public async Task バックアップ状況_退避していないときは案内を出さないこと()
    {
        SetupHealth(new BackupHealthInfo { BackupFolderPath = @"\\fileserver\iccard\backup" });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.IsBackupFolderFallback.Should().BeFalse();
        _viewModel.BackupFolderFallbackText.Should().BeEmpty();
    }

    [Fact]
    public async Task バックアップ状況_最終実施PC名が表示されること()
    {
        SetupHealth(new BackupHealthInfo { LastSuccessMachineName = "PC-KEIRI-01" });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.LastBackupMachineText.Should().Be("最終実施PC: PC-KEIRI-01");
    }

    // Issue #2264: バックアップ先は共有 DB に保存され全 PC に効くため、いつ・どの PC で変わったかを F6 に示す

    [Fact]
    public async Task バックアップ状況_バックアップ先の最終変更が記録なしなら記録なしと表示されること()
    {
        SetupHealth(new BackupHealthInfo { BackupPathChangedAt = null });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.BackupPathChangeText.Should().Be(
            "バックアップ先の最終変更: 記録なし（設定画面（F5）で変更すると表示されます）");
    }

    [Fact]
    public async Task バックアップ状況_ローカルモードではバックアップ先の最終変更日時だけを表示すること()
    {
        SetupHealth(new BackupHealthInfo
        {
            BackupPathChangedAt = new DateTime(2026, 10, 13, 14, 5, 0),
            BackupPathChangedMachineName = "PC-KEIRI-02"
        });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.BackupPathChangeText.Should().Be("バックアップ先の最終変更: 2026/10/13 14:05",
            "ローカルモードでは自 PC しか変更し得ないため PC 名を出さない（最終実施PC と同じ扱い。#1689）");
    }

    [Fact]
    public async Task バックアップ状況_共有モードではバックアップ先を変更したPC名も表示すること()
    {
        SetupHealth(new BackupHealthInfo
        {
            BackupPathChangedAt = new DateTime(2026, 10, 13, 14, 5, 0),
            BackupPathChangedMachineName = "PC-KEIRI-02"
        });
        var sharedViewModel = CreateViewModelWithSharedMode(@"\\server\share\iccard.db");

        await sharedViewModel.LoadBackupHealthAsync();

        sharedViewModel.BackupPathChangeText.Should().Be(
            "バックアップ先の最終変更: 2026/10/13 14:05（変更したPC: PC-KEIRI-02）");
    }

    [Fact]
    public async Task バックアップ状況_VACUUM実施日と実施PCが表示されること()
    {
        SetupHealth(new BackupHealthInfo
        {
            LastVacuumDate = new DateTime(2026, 7, 10),
            LastVacuumMachineName = "PC-KEIRI-03"
        });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.LastVacuumText.Should().Be("最終最適化(VACUUM): 2026/07/10（実施PC: PC-KEIRI-03）");
    }

    [Fact]
    public async Task バックアップ状況_VACUUM未実行なら未実行と表示されること()
    {
        SetupHealth(new BackupHealthInfo { LastVacuumDate = null });

        await _viewModel.LoadBackupHealthAsync();

        _viewModel.LastVacuumText.Should().Be("最終最適化(VACUUM): 未実行");
    }

    [Fact]
    public void バックアップ状況_共有モードでのみPC名関連を表示すること()
    {
        // ローカルモードでは実施PCが自明なため表示しない
        _viewModel.IsSharedMode.Should().BeFalse();

        var sharedViewModel = CreateViewModelWithSharedMode(@"\\server\share\iccard.db");
        sharedViewModel.IsSharedMode.Should().BeTrue();
    }

    [Fact]
    public async Task バックアップ状況_読み込み時に表示プロパティの変更通知が発火すること()
    {
        var changed = new List<string>();
        _viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        SetupHealth(new BackupHealthInfo { LastSuccessAt = DateTime.Now, GenerationCount = 3 });

        await _viewModel.LoadBackupHealthAsync();

        changed.Should().Contain(nameof(SystemManageViewModel.LastBackupSuccessText));
        changed.Should().Contain(nameof(SystemManageViewModel.BackupGenerationText));
        changed.Should().Contain(nameof(SystemManageViewModel.BackupFreeSpaceText));
        changed.Should().Contain(nameof(SystemManageViewModel.IsBackupStale));
        changed.Should().Contain(nameof(SystemManageViewModel.BackupHealthIcon));
    }

    [Fact]
    public async Task バックアップ一覧読み込み時に健全性も更新されること()
    {
        // 一覧と健全性は同じフォルダの状態を映すため、手動バックアップ直後も同時に更新される
        await _viewModel.LoadBackupsAsync();

        _backupHealthServiceMock.Verify(s => s.GetHealthAsync(), Times.AtLeastOnce);
    }

    #endregion

    #region モーダル表示中は処理中オーバーレイを出さないこと（Issue #1793）

    [Fact]
    public async Task RestoreAsync_バックアップ失敗時の続行確認ダイアログ表示中はIsBusyがfalseであること()
    {
        // Arrange - リストア前バックアップに失敗させ、BeginBusy("リストア中...") の内側の
        // 続行確認へ到達させる。この確認はスコープの前へ移せない（直前の CreateBackupAsync の
        // 結果を見て初めて必要性が決まる）ため、SuspendBusy による一時中断が要る。
        const string backupPath = "/backups/backup_20260501_120000.db";
        bool? isBusyAtContinueDialog = null;

        _viewModel.SelectedBackup = new BackupFileInfo
        {
            FileName = "backup_20260501_120000.db",
            FilePath = backupPath,
            CreatedAt = DateTime.Now
        };
        System.IO.Directory.CreateDirectory(TempBackupFolder);
        _settingsRepositoryMock.Setup(r => r.GetAppSettingsAsync())
            .ReturnsAsync(new AppSettings { BackupPath = TempBackupFolder });
        _backupServiceMock.Setup(s => s.CreateBackupAsync(It.IsAny<string>())).ReturnsAsync(false);
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync())
            .ReturnsAsync(Enumerable.Empty<BackupFileInfo>());

        _dialogServiceMock
            .Setup(d => d.ShowWarningConfirmation(It.IsAny<string>(), It.Is<string>(t => t == "リストアの確認")))
            .Returns(true);
        _dialogServiceMock
            .Setup(d => d.ShowWarningConfirmation(It.IsAny<string>(), It.Is<string>(t => t == "警告")))
            .Callback(() => isBusyAtContinueDialog = _viewModel.IsBusy)
            .Returns(false);

        // Act
        await _viewModel.RestoreAsync();

        // Assert
        isBusyAtContinueDialog.Should().BeFalse(
            "6 年保存の台帳 DB を上書きするか否かの決定を、背後で「リストア中...」が回っている状態で迫ってはいけない");
    }

    #endregion

    #region 監査ログ記録の失敗を本体の失敗として扱わない（Issue #2130）

    // 修正前は LogBackupAsync / LogRestoreAsync が本体と同じ try の中にあり、operation_log への
    // INSERT が失敗すると catch が成功表示を失敗文言で上書きしていた（バックアップ作成は一覧の再読込も
    // 飛ばされる）。失敗の注入は #1741 / #2111 と同じくリポジトリ境界（IOperationLogRepository）で行い、
    // 本番と同じ経路で例外を伝播させる。
    // 対になる「正常時は正しいパスが記録されること」は実 DB（in-memory）へ記録させて読み返す。

    private const string RestoreCompletedStatus = "リストアが完了しました。アプリケーションを再起動してください。";

    /// <summary>
    /// operation_log への INSERT だけが失敗する ViewModel を作る（他の依存は既定のモックを共有する）
    /// </summary>
    private SystemManageViewModel CreateViewModelWithFailingAuditLog()
    {
        var failingRepository = new Mock<IOperationLogRepository>();
        failingRepository
            .Setup(r => r.InsertAsync(It.IsAny<OperationLog>()))
            .ThrowsAsync(new InvalidOperationException("operation_log への書き込みに失敗しました"));

        var operationLogger = new OperationLogger(
            failingRepository.Object,
            new CurrentOperatorContext(new SystemClock()));

        return new SystemManageViewModel(
            _backupServiceMock.Object,
            _settingsRepositoryMock.Object,
            _navigationServiceMock.Object,
            operationLogger,
            _safeFileLauncherMock.Object,
            _databaseInfoMock.Object,
            _staffAuthServiceMock.Object,
            _backupHealthServiceMock.Object,
            _dialogServiceMock.Object);
    }

    /// <summary>
    /// リストア元ごとの一時コピーのパス（モックが返す合格の結果を見分けるための値。実ファイルは作らない）
    /// </summary>
    private static string StagedPathFor(string sourcePath) => "staged:" + sourcePath;

    /// <summary>リストア元ごとの、一時コピーを破棄した回数（Issue #2269）</summary>
    private readonly Dictionary<string, int> _stagedCopyDisposals = new();

    /// <summary>
    /// 検証に合格した結果（一時コピーを持つ）を作る。破棄の回数を <see cref="_stagedCopyDisposals"/> に数える
    /// </summary>
    private RestoreSourceValidationResult PreparedFor(string sourcePath)
        => RestoreSourceValidationResult.ValidWithStagedCopy(
            StagedPathFor(sourcePath),
            () => _stagedCopyDisposals[sourcePath] = _stagedCopyDisposals.TryGetValue(sourcePath, out var n) ? n + 1 : 1);

    /// <summary>
    /// リストアが最後まで成功する準備（認証・確認の承諾・リストア前バックアップ成功・置き換え成功）
    /// </summary>
    private void SetupSuccessfulRestore(string sourcePath)
    {
        System.IO.Directory.CreateDirectory(TempBackupFolder);
        _settingsRepositoryMock.Setup(r => r.GetAppSettingsAsync())
            .ReturnsAsync(new AppSettings { BackupPath = TempBackupFolder });
        _backupServiceMock.Setup(s => s.CreateBackupAsync(It.IsAny<string>())).ReturnsAsync(true);
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync())
            .ReturnsAsync(Enumerable.Empty<BackupFileInfo>());
        _backupServiceMock.Setup(s => s.RestoreFromPreparedSourceAsync(It.Is<RestoreSourceValidationResult>(r => r.StagedCopyPath == StagedPathFor(sourcePath)))).ReturnsAsync(true);
        _dialogServiceMock
            .Setup(d => d.ShowWarningConfirmation(It.IsAny<string>(), It.Is<string>(t => t == "リストアの確認")))
            .Returns(true);
    }

    /// <summary>
    /// 実 DB に記録された、指定したファイル名を対象とする唯一の操作ログ
    /// </summary>
    private async Task<OperationLog> GetSingleDatabaseLogAsync(string fileName)
    {
        var logs = (await new OperationLogRepository(_dbContext)
            .GetByTargetAsync(OperationLogger.Tables.Database, fileName)).ToList();
        logs.Should().ContainSingle($"{fileName} を対象とする操作ログがちょうど 1 件記録されているべき");
        return logs.Single();
    }

    private static string ReadLoggedFilePath(OperationLog log)
    {
        using var document = System.Text.Json.JsonDocument.Parse(log.AfterData!);
        return document.RootElement.GetProperty("FilePath").GetString()!;
    }

    [Fact]
    public async Task CreateBackupCoreAsync_監査ログ記録が失敗しても成功表示を保ち一覧を再読込すること()
    {
        // Arrange: 作成は成功し、operation_log への記録だけが失敗する
        const string backupPath = "/backups/backup_manual_20260925_101500.db";
        var viewModel = CreateViewModelWithFailingAuditLog();
        _backupServiceMock.Setup(s => s.CreateManualBackupAsync(backupPath)).ReturnsAsync(true);
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync())
            .ReturnsAsync(new List<BackupFileInfo>
            {
                new BackupFileInfo { FileName = "backup_manual_20260925_101500.db", FilePath = backupPath, CreatedAt = DateTime.Now },
            });

        // Act
        await viewModel.CreateBackupCoreAsync(backupPath);

        // Assert: 作成済みのバックアップを「失敗」と表示しない
        viewModel.StatusMessage.Should().Be("バックアップを作成しました: backup_manual_20260925_101500.db");
        viewModel.IsStatusError.Should().BeFalse();
        viewModel.LastBackupFile.Should().Be(backupPath);

        // Assert: 記録の失敗で一覧の再読込が飛ばされず、作ったファイルが一覧に出る
        _backupServiceMock.Verify(s => s.GetBackupFilesAsync(), Times.Once,
            "記録が失敗しても一覧の再読込まで進むべき（飛ばされると職員が作り直し、同じ時点の世代が重複する）");
        viewModel.BackupFiles.Select(f => f.FilePath).Should().Equal(backupPath);

        // Assert: 記録の失敗は職員へ通知しない（エクスポート #2111 と同じ判断。案内すべき復旧行動が無い）
        _navigationServiceMock.Verify(n => n.ShowWarning(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _navigationServiceMock.Verify(n => n.ShowError(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task CreateBackupCoreAsync_正常時は作成したバックアップのパスが操作ログへ記録されること()
    {
        // Arrange: 実 DB へ記録する既定の ViewModel
        const string backupPath = "/backups/backup_manual_20260925_111500.db";
        _backupServiceMock.Setup(s => s.CreateManualBackupAsync(backupPath)).ReturnsAsync(true);
        _backupServiceMock.Setup(s => s.GetBackupFilesAsync())
            .ReturnsAsync(Enumerable.Empty<BackupFileInfo>());

        // Act
        await _viewModel.CreateBackupCoreAsync(backupPath);

        // Assert
        var log = await GetSingleDatabaseLogAsync("backup_manual_20260925_111500.db");
        log.Action.Should().Be(OperationLogger.Actions.Backup);
        ReadLoggedFilePath(log).Should().Be(backupPath);
        _viewModel.StatusMessage.Should().Be("バックアップを作成しました: backup_manual_20260925_111500.db");
    }

    [Fact]
    public async Task RestoreAsync_監査ログ記録が失敗しても成功表示を保ちやり直さないよう案内すること()
    {
        // Arrange
        const string sourcePath = "/backups/backup_20260901_090000.db";
        var viewModel = CreateViewModelWithFailingAuditLog();
        viewModel.SelectedBackup = new BackupFileInfo
        {
            FileName = "backup_20260901_090000.db",
            FilePath = sourcePath,
            CreatedAt = new DateTime(2026, 9, 1, 9, 0, 0)
        };
        SetupSuccessfulRestore(sourcePath);

        bool? isBusyAtWarning = null;
        _navigationServiceMock
            .Setup(n => n.ShowWarning(It.IsAny<string>(), It.IsAny<string>()))
            .Callback(() => isBusyAtWarning = viewModel.IsBusy);

        // Act
        await viewModel.RestoreAsync();

        // Assert: 置き換え済みのリストアを「失敗」と表示しない（赤にもしない）
        viewModel.StatusMessage.Should().StartWith(RestoreCompletedStatus);
        viewModel.StatusMessage.Should().Contain("やり直さないでください");
        viewModel.StatusMessage.Should().NotContain("リストアに失敗しました");
        viewModel.IsStatusError.Should().BeFalse();

        // Assert: 完了ダイアログは警告へ切り替わり、やり直さないよう案内する
        _navigationServiceMock.Verify(
            n => n.ShowWarning(
                It.Is<string>(m => m.Contains("再起動してください") && m.EndsWith(SystemManageViewModel.RestoreAuditLogFailureNotice)),
                "リストア完了（操作ログ記録の失敗あり）"),
            Times.Once);
        _navigationServiceMock.Verify(n => n.ShowInformation(It.IsAny<string>(), It.IsAny<string>()), Times.Never,
            "記録の失敗を通常の完了として隠さない");
        isBusyAtWarning.Should().BeFalse("Issue #1383: ダイアログ表示時にはプログレスバーが閉じていること");
    }

    [Fact]
    public async Task RestoreAsync_正常時は選択したバックアップのパスが記録され通常の完了ダイアログを出すこと()
    {
        // Arrange: 実 DB へ記録する既定の ViewModel
        const string sourcePath = "/backups/backup_20260902_090000.db";
        _viewModel.SelectedBackup = new BackupFileInfo
        {
            FileName = "backup_20260902_090000.db",
            FilePath = sourcePath,
            CreatedAt = new DateTime(2026, 9, 2, 9, 0, 0)
        };
        SetupSuccessfulRestore(sourcePath);

        // Act
        await _viewModel.RestoreAsync();

        // Assert
        var log = await GetSingleDatabaseLogAsync("backup_20260902_090000.db");
        log.Action.Should().Be(OperationLogger.Actions.Restore);
        ReadLoggedFilePath(log).Should().Be(sourcePath);

        _viewModel.StatusMessage.Should().Be(RestoreCompletedStatus);
        _viewModel.IsStatusError.Should().BeFalse();
        _navigationServiceMock.Verify(
            n => n.ShowInformation(It.Is<string>(m => m.Contains("再起動してください")), "リストア完了"),
            Times.Once);
        _navigationServiceMock.Verify(n => n.ShowWarning(It.IsAny<string>(), It.IsAny<string>()), Times.Never,
            "記録できたときに記録の失敗を案内しない");
    }

    [Fact]
    public async Task RestoreAsync_置き換えに失敗したときは記録せず完了ダイアログも出さないこと()
    {
        // Arrange: 置き換えだけが失敗する（記録の失敗と取り違えて「完了」側へ倒れないことの対）
        const string sourcePath = "/backups/backup_20260903_090000.db";
        _viewModel.SelectedBackup = new BackupFileInfo
        {
            FileName = "backup_20260903_090000.db",
            FilePath = sourcePath,
            CreatedAt = new DateTime(2026, 9, 3, 9, 0, 0)
        };
        SetupSuccessfulRestore(sourcePath);
        _backupServiceMock.Setup(s => s.RestoreFromPreparedSourceAsync(It.IsAny<RestoreSourceValidationResult>())).ReturnsAsync(false);

        // Act
        await _viewModel.RestoreAsync();

        // Assert
        var logs = await new OperationLogRepository(_dbContext)
            .GetByTargetAsync(OperationLogger.Tables.Database, "backup_20260903_090000.db");
        logs.Should().BeEmpty("置き換えていないリストアを操作ログへ記録しない");
        _viewModel.StatusMessage.Should().Be(SystemManageViewModel.BuildRestoreFailedMessage(isSharedMode: false));
        _viewModel.IsStatusError.Should().BeTrue();
        _navigationServiceMock.Verify(n => n.ShowInformation(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _navigationServiceMock.Verify(n => n.ShowWarning(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    /// <summary>
    /// Issue #2379: 置き換えの失敗の案内は、一時コピーへ採番を書けずに中止した場合（ディスク不足）も原因と対処を外さないこと。
    /// 共有モードでは他の PC の接続はこの時点で確認済みのため、空き容量の可能性と「空きを作ってから」の案内が要る。
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BuildRestoreFailedMessage_一時フォルダーの空き容量不足の可能性と対処を含むこと(bool isSharedMode)
    {
        var message = SystemManageViewModel.BuildRestoreFailedMessage(isSharedMode);

        message.Should().StartWith("リストアに失敗しました。");
        message.Should().Contain("ディスク（一時フォルダーのあるドライブ。通常は C ドライブ）の空き容量が不足している可能性があります。");
        message.Should().Contain("ディスクの空きを作ってから再度お試しください。");
        message.Should().Contain(isSharedMode ? "他のPCでアプリケーションが起動中" : "バックアップファイルが破損している",
            "既存の原因の案内も残す");
    }

    [Fact]
    public async Task RestoreFromFileCoreAsync_監査ログ記録が失敗しても成功表示を保ちやり直さないよう案内すること()
    {
        // Arrange
        const string sourcePath = "/external/iccard_20260904.db";
        var viewModel = CreateViewModelWithFailingAuditLog();
        SetupSuccessfulRestore(sourcePath);

        // Act
        await viewModel.RestoreFromFileCoreAsync(sourcePath);

        // Assert
        viewModel.StatusMessage.Should().StartWith(RestoreCompletedStatus);
        viewModel.StatusMessage.Should().Contain("やり直さないでください");
        viewModel.IsStatusError.Should().BeFalse();
        _navigationServiceMock.Verify(
            n => n.ShowWarning(
                It.Is<string>(m => m.EndsWith(SystemManageViewModel.RestoreAuditLogFailureNotice)),
                "リストア完了（操作ログ記録の失敗あり）"),
            Times.Once);
        _navigationServiceMock.Verify(n => n.ShowInformation(It.IsAny<string>(), It.IsAny<string>()), Times.Never);

        // Assert: 外部ファイルからのリストアは完了後に一覧を読み直す（従来の挙動を記録の失敗でも保つ）
        _backupServiceMock.Verify(s => s.GetBackupFilesAsync(), Times.Once);
    }

    [Fact]
    public async Task RestoreFromFileCoreAsync_正常時は指定したファイルのパスが記録され通常の完了ダイアログを出すこと()
    {
        // Arrange
        const string sourcePath = "/external/iccard_20260905.db";
        SetupSuccessfulRestore(sourcePath);

        // Act
        await _viewModel.RestoreFromFileCoreAsync(sourcePath);

        // Assert
        _backupServiceMock.Verify(s => s.RestoreFromPreparedSourceAsync(It.Is<RestoreSourceValidationResult>(r => r.StagedCopyPath == StagedPathFor(sourcePath))), Times.Once);
        var log = await GetSingleDatabaseLogAsync("iccard_20260905.db");
        log.Action.Should().Be(OperationLogger.Actions.Restore);
        ReadLoggedFilePath(log).Should().Be(sourcePath);

        _viewModel.StatusMessage.Should().Be(RestoreCompletedStatus);
        _navigationServiceMock.Verify(
            n => n.ShowInformation(It.Is<string>(m => m.Contains("再起動してください")), "リストア完了"),
            Times.Once);
        _navigationServiceMock.Verify(n => n.ShowWarning(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task RestoreFromFileCoreAsync_認証がキャンセルされた場合_リストアを実行しないこと()
    {
        // Arrange: 後続（確認・リストア前バックアップ・置き換え）はすべて成功する準備をしたうえで、
        // 認証だけを崩す（testing.md #2104「ガードで止まったことは、後続を成功する側に設定してから表明する」）。
        // ファイル選択の後ろを抽出した際に #1705 の認証ゲートを落としていないことを固定する。
        const string sourcePath = "/external/iccard_20260906.db";
        SetupSuccessfulRestore(sourcePath);
        _staffAuthServiceMock
            .Setup(a => a.RequestAuthenticationAsync(It.IsAny<string>()))
            .ReturnsAsync((StaffAuthResult?)null);

        // Act
        await _viewModel.RestoreFromFileCoreAsync(sourcePath);

        // Assert
        _backupServiceMock.Verify(b => b.RestoreFromPreparedSourceAsync(It.IsAny<RestoreSourceValidationResult>()), Times.Never);
        _dialogServiceMock.Verify(
            d => d.ShowWarningConfirmation(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _viewModel.StatusMessage.Should().Contain("職員認証");
    }

    [Fact]
    public async Task RestoreFromFileCoreAsync_置き換えに失敗したときは一覧を読み直さず失敗表示を残すこと()
    {
        // Arrange: 置き換えだけが失敗する。一覧の再読込はリストアした場合に限る（修正前も成功時のみ）
        const string sourcePath = "/external/iccard_20260907.db";
        SetupSuccessfulRestore(sourcePath);
        _backupServiceMock.Setup(s => s.RestoreFromPreparedSourceAsync(It.IsAny<RestoreSourceValidationResult>())).ReturnsAsync(false);

        // Act
        await _viewModel.RestoreFromFileCoreAsync(sourcePath);

        // Assert
        _backupServiceMock.Verify(s => s.GetBackupFilesAsync(), Times.Never,
            "リストアしていないのに一覧を読み直さない");
        _viewModel.StatusMessage.Should().StartWith("リストアに失敗しました");
        _viewModel.IsStatusError.Should().BeTrue();
        _navigationServiceMock.Verify(n => n.ShowInformation(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _navigationServiceMock.Verify(n => n.ShowWarning(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    // Issue #2269: リストア元の検証に不合格なら、リストア前バックアップ（退避）も置き換えも行わない。
    // 後続（確認の承諾・リストア前バックアップ・置き換え）はすべて成功する準備をしたうえで、検証だけを崩す
    // （testing.md #2104「ガードで止まったことは、後続を成功する側に設定してから表明する」）。

    [Fact]
    public async Task RestoreFromFileCoreAsync_検証に不合格なら退避もリストアもせず理由を表示すること()
    {
        // Arrange
        const string sourcePath = "/external/tampered.db";
        SetupSuccessfulRestore(sourcePath);
        var rejection = RestoreSourceValidationResult.UnexpectedSchemaObject();
        _backupServiceMock.Setup(s => s.PrepareRestoreSourceAsync(sourcePath)).ReturnsAsync(rejection);

        // Act
        await _viewModel.RestoreFromFileCoreAsync(sourcePath);

        // Assert: 既存のフロー（職員認証 → 確認）は保ったまま、検証で止まる
        _staffAuthServiceMock.Verify(a => a.RequestAuthenticationAsync(It.IsAny<string>()), Times.Once);
        _dialogServiceMock.Verify(d => d.ShowWarningConfirmation(It.IsAny<string>(), "リストアの確認"), Times.Once);
        _backupServiceMock.Verify(s => s.PrepareRestoreSourceAsync(sourcePath), Times.Once);
        _backupServiceMock.Verify(s => s.CreateBackupAsync(It.IsAny<string>()), Times.Never,
            "不合格のファイルのためにリストア前バックアップ（退避）を作らない");
        _backupServiceMock.Verify(s => s.RestoreFromPreparedSourceAsync(It.IsAny<RestoreSourceValidationResult>()), Times.Never);
        _viewModel.StatusMessage.Should().Be(rejection.UserMessage);
        _viewModel.IsStatusError.Should().BeTrue();
        _backupServiceMock.Verify(s => s.GetBackupFilesAsync(), Times.Never);
        _navigationServiceMock.Verify(n => n.ShowInformation(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        (await new OperationLogRepository(_dbContext).GetByTargetAsync(OperationLogger.Tables.Database, "tampered.db"))
            .Should().BeEmpty("リストアしていないので記録しない");
    }

    [Fact]
    public async Task RestoreAsync_選択したバックアップが検証に不合格なら退避もリストアもしないこと()
    {
        // Arrange
        const string backupPath = "/backups/backup_20260601_090000.db";
        _viewModel.SelectedBackup = new BackupFileInfo
        {
            FileName = "backup_20260601_090000.db",
            FilePath = backupPath,
            CreatedAt = DateTime.Now
        };
        SetupSuccessfulRestore(backupPath);
        var rejection = RestoreSourceValidationResult.NewerSchemaVersion(99, 11);
        _backupServiceMock.Setup(s => s.PrepareRestoreSourceAsync(backupPath)).ReturnsAsync(rejection);

        // Act
        await _viewModel.RestoreAsync();

        // Assert
        _backupServiceMock.Verify(s => s.CreateBackupAsync(It.IsAny<string>()), Times.Never);
        _backupServiceMock.Verify(s => s.RestoreFromPreparedSourceAsync(It.IsAny<RestoreSourceValidationResult>()), Times.Never);
        _viewModel.StatusMessage.Should().Be(rejection.UserMessage);
        _viewModel.IsStatusError.Should().BeTrue();
    }

    [Fact]
    public async Task RestoreFromFileCoreAsync_検証に合格したら検証の後にリストア前バックアップを作ること()
    {
        // Arrange: 呼び出し順を記録する（検証より先に退避を作ると、不合格でも退避が残る）
        const string sourcePath = "/external/valid.db";
        SetupSuccessfulRestore(sourcePath);
        var calls = new List<string>();
        _backupServiceMock.Setup(s => s.PrepareRestoreSourceAsync(sourcePath))
            .Callback(() => calls.Add("validate"))
            .ReturnsAsync(PreparedFor(sourcePath));
        _backupServiceMock.Setup(s => s.CreateBackupAsync(It.IsAny<string>()))
            .Callback(() => calls.Add("pre-restore-backup"))
            .ReturnsAsync(true);
        _backupServiceMock.Setup(s => s.RestoreFromPreparedSourceAsync(It.IsAny<RestoreSourceValidationResult>()))
            .Callback(() => calls.Add("restore"))
            .ReturnsAsync(true);

        // Act
        await _viewModel.RestoreFromFileCoreAsync(sourcePath);

        // Assert
        calls.Should().Equal("validate", "pre-restore-backup", "restore");
        _viewModel.StatusMessage.Should().Be(RestoreCompletedStatus);
    }

    /// <summary>
    /// Issue #2304: リストア前バックアップは成功日時を記録しない経路（CreateBackupAsync）で作る。
    /// リストアが成功すると DB は置き換わり、記録も消えるため、手動バックアップとは数えない。
    /// </summary>
    [Fact]
    public async Task RestoreFromFileCoreAsync_リストア前バックアップは成功日時を記録しない経路で作ること()
    {
        // Arrange
        const string sourcePath = "/external/pre_restore_not_recorded.db";
        SetupSuccessfulRestore(sourcePath);

        // Act
        await _viewModel.RestoreFromFileCoreAsync(sourcePath);

        // Assert
        _viewModel.StatusMessage.Should().Be(RestoreCompletedStatus);
        _backupServiceMock.Verify(s => s.CreateBackupAsync(It.IsAny<string>()), Times.Once);
        _backupServiceMock.Verify(s => s.CreateManualBackupAsync(It.IsAny<string>()), Times.Never,
            "リストア前バックアップを手動バックアップとして記録しない");
    }

    [Fact]
    public async Task RestoreFromFileCoreAsync_置き換えに使った一時コピーを最後に一度だけ破棄すること()
    {
        // Arrange
        const string sourcePath = "/external/dispose_after_restore.db";
        SetupSuccessfulRestore(sourcePath);

        // Act
        await _viewModel.RestoreFromFileCoreAsync(sourcePath);

        // Assert: 置き換えは検証した一時コピーで行い、その後に一時コピーを破棄する
        _backupServiceMock.Verify(s => s.RestoreFromPreparedSourceAsync(It.Is<RestoreSourceValidationResult>(r => r.StagedCopyPath == StagedPathFor(sourcePath))), Times.Once);
        _stagedCopyDisposals.Should().ContainKey(sourcePath).WhoseValue.Should().Be(1);
    }

    [Fact]
    public async Task RestoreFromFileCoreAsync_リストア前バックアップの失敗で中止しても一時コピーを破棄すること()
    {
        // Arrange: リストア前バックアップが失敗し、続行確認で「いいえ」を選ぶ
        const string sourcePath = "/external/dispose_on_cancel.db";
        SetupSuccessfulRestore(sourcePath);
        _backupServiceMock.Setup(s => s.CreateBackupAsync(It.IsAny<string>())).ReturnsAsync(false);
        _dialogServiceMock.Setup(d => d.ShowWarningConfirmation(It.IsAny<string>(), "警告")).Returns(false);

        // Act
        await _viewModel.RestoreFromFileCoreAsync(sourcePath);

        // Assert
        _backupServiceMock.Verify(s => s.RestoreFromPreparedSourceAsync(It.IsAny<RestoreSourceValidationResult>()), Times.Never);
        _stagedCopyDisposals.Should().ContainKey(sourcePath).WhoseValue.Should().Be(1, "中止した経路でも一時コピーを残さない");
    }

    [Fact]
    public void RestoreAuditLogFailureNotice_3要素を満たしリストアのやり直しを促さないこと()
    {
        var notice = SystemManageViewModel.RestoreAuditLogFailureNotice.Trim();

        notice.Should().Contain("操作ログへの記録に失敗しました", "何が");
        notice.Should().Contain("リストアは完了しています", "なぜ: 本体は完了済みであること");
        notice.Should().Contain("リストアをやり直さないでください", "どうすれば: 再実行は台帳 DB を上書きし得る");
        notice.Should().MatchRegex("してください。$", "行動指示で終わるべき");
        notice.Should().NotContain("再度", "リストアの再実行を促す語を含めない");
    }

    #endregion

    #region バックアップ先に届かないときのリストア（Issue #2531）

    private const string UnreachableBackupFolder = @"\\server\share\backup";

    private static readonly string FallbackBackupFolder = System.IO.Path.Combine(TempBackupFolder, "default");

    private void SetupBackupFolderFallback() =>
        _backupServiceMock.Setup(s => s.ResolveBackupFolderDetailAsync())
            .ReturnsAsync(new BackupFolderResolution
            {
                EffectiveFolderPath = FallbackBackupFolder,
                ConfiguredFolderPath = UnreachableBackupFolder,
                FallbackReason = "共有フォルダーに接続できません。",
            });

    [Fact]
    public async Task RestoreFromFileCoreAsync_バックアップ先に届かなければ既定の場所へ退避してリストアし保存した場所を知らせること()
    {
        // Arrange
        const string sourcePath = "/external/unreachable_folder.db";
        SetupSuccessfulRestore(sourcePath);
        SetupBackupFolderFallback();
        string? preRestoreBackupPath = null;
        _backupServiceMock.Setup(s => s.CreateBackupAsync(It.IsAny<string>()))
            .Callback((string path) => preRestoreBackupPath = path)
            .ReturnsAsync(true);

        // Act
        await _viewModel.RestoreFromFileCoreAsync(sourcePath);

        // Assert
        System.IO.Path.GetDirectoryName(preRestoreBackupPath).Should().Be(FallbackBackupFolder);
        System.IO.Path.GetFileName(preRestoreBackupPath).Should().MatchRegex(@"^backup_pre_restore_\d{8}_\d{6}\.db$");
        _viewModel.StatusMessage.Should().Be(RestoreCompletedStatus);
        _dialogServiceMock.Verify(d => d.ShowWarningConfirmation(It.IsAny<string>(), "警告"), Times.Never,
            "既定の場所に保存できたので、バックアップなしで続けるかは尋ねない");
        _navigationServiceMock.Verify(n => n.ShowInformation(
            It.Is<string>(m => m.Contains(UnreachableBackupFolder) && m.Contains(preRestoreBackupPath!)), "リストア完了"), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestoreFromFileCoreAsync_設定を読めなくても既定の場所へ退避を試し失敗したときだけ続けるかを尋ねること(bool backupSucceeds)
    {
        // Arrange: データベースの一部が壊れて設定だけを読めない等。台帳の写しは作れることがある
        const string sourcePath = "/external/folder_unresolved.db";
        SetupSuccessfulRestore(sourcePath);
        _backupServiceMock.Setup(s => s.ResolveBackupFolderDetailAsync())
            .ThrowsAsync(new System.IO.IOException("disk I/O error"));
        var attempted = new List<string>();
        _backupServiceMock.Setup(s => s.CreateBackupAsync(It.IsAny<string>()))
            .Callback((string path) => attempted.Add(path))
            .ReturnsAsync(backupSucceeds);
        _dialogServiceMock.Setup(d => d.ShowWarningConfirmation(It.IsAny<string>(), "警告")).Returns(false);

        // Act
        await _viewModel.RestoreFromFileCoreAsync(sourcePath);

        // Assert
        attempted.Should().ContainSingle();
        System.IO.Path.GetDirectoryName(attempted[0]).Should().Be(PathValidator.GetDefaultBackupPath());
        _dialogServiceMock.Verify(d => d.ShowWarningConfirmation(It.IsAny<string>(), "警告"), backupSucceeds ? Times.Never() : Times.Once());
        _backupServiceMock.Verify(s => s.RestoreFromPreparedSourceAsync(It.IsAny<RestoreSourceValidationResult>()),
            backupSucceeds ? Times.Once() : Times.Never());
        _navigationServiceMock.Verify(n => n.ShowInformation(
            It.Is<string>(m => m.Contains("設定を読めなかった") && m.Contains(attempted[0])), "リストア完了"),
            backupSucceeds ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task RestoreFromFileCoreAsync_退避した後にリストアが失敗したときも保存した場所を知らせること()
    {
        // Arrange
        const string sourcePath = "/external/fallback_then_failed.db";
        SetupSuccessfulRestore(sourcePath);
        SetupBackupFolderFallback();
        _backupServiceMock.Setup(s => s.RestoreFromPreparedSourceAsync(It.IsAny<RestoreSourceValidationResult>())).ReturnsAsync(false);

        // Act
        await _viewModel.RestoreFromFileCoreAsync(sourcePath);

        // Assert
        _viewModel.IsStatusError.Should().BeTrue();
        _viewModel.StatusMessage.Should().StartWith(SystemManageViewModel.BuildRestoreFailedMessage(isSharedMode: false))
            .And.Contain(FallbackBackupFolder);
    }

    [Fact]
    public async Task RestoreAsync_一覧から選んだリストアでも退避した場所を知らせること()
    {
        // Arrange
        const string sourcePath = "/backups/backup_20270102_090000.db";
        SetupSuccessfulRestore(sourcePath);
        SetupBackupFolderFallback();
        _viewModel.SelectedBackup = new BackupFileInfo
        {
            FileName = "backup_20270102_090000.db",
            FilePath = sourcePath,
            CreatedAt = new DateTime(2027, 1, 2, 9, 0, 0),
        };

        // Act
        await _viewModel.RestoreAsync();

        // Assert
        _navigationServiceMock.Verify(n => n.ShowInformation(
            It.Is<string>(m => m.Contains(FallbackBackupFolder)), "リストア完了"), Times.Once);
    }

    [Fact]
    public async Task RestoreFromFileCoreAsync_設定した場所への保存に失敗したら既定の場所で試し直すこと()
    {
        // Arrange: 保存先の検査は通るが、空きが足りない・直後に切断された等で保存に失敗する
        const string sourcePath = "/external/configured_folder_full.db";
        SetupSuccessfulRestore(sourcePath);
        var attempted = new List<string>();
        _backupServiceMock.Setup(s => s.CreateBackupAsync(It.IsAny<string>()))
            .Callback((string path) => attempted.Add(path))
            .ReturnsAsync((string path) => System.IO.Path.GetDirectoryName(path) == PathValidator.GetDefaultBackupPath());

        // Act
        await _viewModel.RestoreFromFileCoreAsync(sourcePath);

        // Assert
        attempted.Select(System.IO.Path.GetDirectoryName).Should().Equal(TempBackupFolder, PathValidator.GetDefaultBackupPath());
        _dialogServiceMock.Verify(d => d.ShowWarningConfirmation(It.IsAny<string>(), "警告"), Times.Never);
        _navigationServiceMock.Verify(n => n.ShowInformation(
            It.Is<string>(m => m.Contains(TempBackupFolder) && m.Contains(attempted[1])), "リストア完了"), Times.Once);
    }

    [Fact]
    public async Task RestoreFromFileCoreAsync_既定の場所にも保存できずに続けたときは保存したと知らせないこと()
    {
        // Arrange
        const string sourcePath = "/external/fallback_failed.db";
        SetupSuccessfulRestore(sourcePath);
        SetupBackupFolderFallback();
        _backupServiceMock.Setup(s => s.CreateBackupAsync(It.IsAny<string>())).ReturnsAsync(false);
        _dialogServiceMock.Setup(d => d.ShowWarningConfirmation(It.IsAny<string>(), "警告")).Returns(true);

        // Act
        await _viewModel.RestoreFromFileCoreAsync(sourcePath);

        // Assert
        _navigationServiceMock.Verify(n => n.ShowInformation(
            It.Is<string>(m => m.StartsWith("リストアが完了しました。") && !m.Contains(FallbackBackupFolder)), "リストア完了"), Times.Once);
    }

    [Fact]
    public async Task RestoreFromFileCoreAsync_操作ログに記録できなかったときも退避した場所を知らせること()
    {
        // Arrange: 完了ダイアログが警告に切り替わる経路
        const string sourcePath = "/backups/fallback_audit_failed.db";
        var viewModel = CreateViewModelWithFailingAuditLog();
        SetupSuccessfulRestore(sourcePath);
        SetupBackupFolderFallback();

        // Act
        await viewModel.RestoreFromFileCoreAsync(sourcePath);

        // Assert
        _navigationServiceMock.Verify(n => n.ShowWarning(
            It.Is<string>(m => m.Contains(FallbackBackupFolder) && m.Contains(SystemManageViewModel.RestoreAuditLogFailureNotice.Trim())),
            "リストア完了（操作ログ記録の失敗あり）"), Times.Once);
    }

    #endregion
}
