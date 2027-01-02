#nullable enable
using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ICCardManager.Common;
using ICCardManager.Data.Repositories;
using ICCardManager.Dtos;
using ICCardManager.Services;
using Microsoft.Win32;

namespace ICCardManager.ViewModels;

/// <summary>
/// システム管理ViewModel（バックアップ/リストア/操作ログ）
/// </summary>
public partial class SystemManageViewModel : ViewModelBase
{
    private readonly BackupService _backupService;
    private readonly ISettingsRepository _settingsRepository;
    private readonly INavigationService _navigationService;
    private readonly OperationLogger _operationLogger;
    private readonly ISafeFileLauncher _safeFileLauncher;
    private readonly IDatabaseInfo _databaseInfo;
    private readonly IStaffAuthService _staffAuthService;
    private readonly IBackupHealthService _backupHealthService;

    /// <summary>
    /// ダイアログ表示（Issue #1793 で <c>MessageBox.Show</c> 直呼びから移行）
    /// </summary>
    /// <remarks>
    /// 移行したのはリストア経路の確認 4 か所。内訳は <c>BeginBusy</c> スコープの内側から出す
    /// 2 か所（リストア前バックアップ失敗時の続行確認。本 Issue の対象）と、その手前の
    /// 入口の確認 2 か所。入口も併せて移したのは、そこが <c>MessageBox</c> 直呼びのままだと
    /// 単体テストが実モーダルに入って止まり、<b>スコープ内側の続行確認へ到達するテストが
    /// 1 件も書けない</b>ため。リストア完了の通知（スコープ外の 2 か所）は Issue #1837 で
    /// 併せて移行し、本クラスに <c>MessageBox</c> の直呼びは残っていない。
    /// Issue #2130 で 2 つのリストア経路の本体を <c>ExecuteRestoreAsync</c> へ、完了通知を
    /// <c>NotifyRestoreCompleted</c> へ寄せたため、スコープ内側の続行確認と完了通知の呼び出し箇所はそれぞれ 1 か所になった
    /// （入口の確認は経路ごとに文言が違うため 2 か所のまま）。
    /// </remarks>
    private readonly IDialogService _dialogService;

    [ObservableProperty]
    private ObservableCollection<BackupFileInfo> _backupFiles = new();

    [ObservableProperty]
    private BackupFileInfo? _selectedBackup;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isStatusError;

    [ObservableProperty]
    private string _lastBackupFile = string.Empty;

    /// <summary>
    /// 最後に作成したバックアップの表示用のパス（「作成先: …」）。<see cref="AppDataPaths.ToDisplayPath"/> を通す（Issue #2435）。
    /// </summary>
    /// <remarks>
    /// <see cref="LastBackupFile"/> は作成したファイルの実際のパスのまま持つ（表示の有無の判定とテストが使う）。
    /// </remarks>
    public string LastBackupFileDisplay => AppDataPaths.ToDisplayPath(LastBackupFile);

    partial void OnLastBackupFileChanged(string value) => OnPropertyChanged(nameof(LastBackupFileDisplay));

    /// <summary>
    /// 選択されたバックアップがあるか
    /// </summary>
    public bool HasSelectedBackup => SelectedBackup != null;

    /// <summary>
    /// 現在使用中のデータベースファイルのパス（Issue #1686、常設表示用）
    /// </summary>
    /// <remarks>表示は <see cref="AppDataPaths.ToDisplayPath"/> を通す（撮影用に置き場所を差し替えた DEBUG ビルドの起動だけ読み替える。Issue #2435）</remarks>
    public string DatabasePathDisplay => AppDataPaths.ToDisplayPath(_databaseInfo.DatabasePath);

    /// <summary>
    /// データベースの動作モード表示（Issue #1686）。
    /// 共有フォルダモードか、このPC内のローカルモードかを常時表示する
    /// </summary>
    public string DatabaseModeText => _databaseInfo.IsSharedMode
        ? "共有モード（複数のPCでデータベースを共有しています）"
        : "ローカルモード（このPCの中に保存されています）";

    /// <summary>
    /// データベースの動作モードアイコン（Issue #1686）。
    /// ステータスバーの共有モードインジケーター（🔗）と同じ図像を使用し、色以外の手段でもモードを伝達する
    /// </summary>
    public string DatabaseModeIcon => _databaseInfo.IsSharedMode ? "🔗" : "💻";

    // --- バックアップ健全性（Issue #1689） ---
    // 「バックアップが正しく動き続けているか」を管理者がこの画面だけで判断できるようにする。
    // 表示文字列を ViewModel 側で組み立てるのは、XAML の StringFormat では
    // 「記録なし」「本日／昨日／N日前」のような条件分岐を表現できないため。

    [ObservableProperty]
    private BackupHealthInfo? _backupHealth;

    /// <summary>
    /// 最終バックアップ成功日時の表示テキスト
    /// </summary>
    public string LastBackupSuccessText
    {
        get
        {
            if (BackupHealth?.LastSuccessAt == null)
            {
                return "最終成功: 記録なし（次回のバックアップ成功後に表示されます）";
            }

            var elapsed = BackupHealth.GetDaysSinceLastSuccess(DateTime.Now) ?? 0;
            var elapsedText = elapsed == 0 ? "本日" : elapsed == 1 ? "昨日" : $"{elapsed}日前";
            return $"最終成功: {DisplayFormatters.FormatDateTime(BackupHealth.LastSuccessAt)}（{elapsedText}）";
        }
    }

    /// <summary>
    /// バックアップが長期間成功していない状態か（警告色・警告アイコンの切り替えに使用）
    /// </summary>
    public bool IsBackupStale
    {
        get
        {
            var elapsed = BackupHealth?.GetDaysSinceLastSuccess(DateTime.Now);
            return elapsed != null && elapsed > AppConstants.BackupStaleWarningDays;
        }
    }

    /// <summary>
    /// バックアップ健全性アイコン（色に依存せず状態を伝えるため、UI/UX原則に従いアイコンでも表現する）
    /// </summary>
    public string BackupHealthIcon => IsBackupStale ? "⚠" : "✔";

    /// <summary>
    /// 保持世代数の表示テキスト（例: 「保持世代: 12件（自動: 直近30日分 / 手動: 最新10件）」）
    /// </summary>
    /// <remarks>
    /// Issue #1813: 上限を単一の件数で示すと、共有モードで 1 日に何世代も生まれる実態と
    /// 「◯/30」という表示が食い違う（30 世代でも実効 1.5 日分にしかならない）。
    /// 現存件数と保持ルールの両方を示し、何がどれだけ遡れるのかを画面から読み取れるようにする。
    /// </remarks>
    public string BackupGenerationText =>
        $"保持世代: {BackupHealth?.GenerationCount ?? 0}件" +
        $"（自動: 直近{BackupHealth?.RetentionDays ?? AppConstants.BackupRetentionDays}日分" +
        $" / 手動: 最新{BackupHealth?.MaxManualGenerations ?? AppConstants.MaxManualBackupGenerations}件）";

    /// <summary>
    /// 保存先の空き容量の表示テキスト
    /// </summary>
    public string BackupFreeSpaceText =>
        $"保存先の空き容量: {DiskSpaceHelper.FormatBytes(BackupHealth?.FreeSpaceBytes)}";

    /// <summary>
    /// バックアップ保存先フォルダの表示テキスト
    /// </summary>
    /// <remarks>表示は <see cref="AppDataPaths.ToDisplayPath"/> を通す（Issue #2435。<see cref="DatabasePathDisplay"/> と同じ）</remarks>
    public string BackupFolderText => $"保存先: {AppDataPaths.ToDisplayPath(BackupHealth?.BackupFolderPath) ?? "-"}";

    /// <summary>
    /// 設定したバックアップ先が使えず既定パスへ退避しているか（Issue #1924）
    /// </summary>
    public bool IsBackupFolderFallback => BackupHealth?.IsBackupFolderFallback == true;

    /// <summary>
    /// 退避しているときに表示する案内文（Issue #1924）
    /// </summary>
    /// <remarks>
    /// <para>
    /// 「何が／なぜ／どうすれば」の3要素（<c>.claude/rules/error-messages.md</c>）で組み立てる。
    /// 「なぜ」は検証が返した理由をそのまま載せる — 退避の原因は到達不可・権限不足・
    /// パス形式の誤りなど複数あり、ここで丸めると管理者が原因に到達できない。
    /// </para>
    /// <para>
    /// バックアップ自体は既定パスへ成功しているため、長期未成功の警告（Issue #1689）は出ない。
    /// この行が、設定した共有フォルダーに世代が増えないことの唯一の手掛かりになる。
    /// </para>
    /// </remarks>
    public string BackupFolderFallbackText =>
        !IsBackupFolderFallback
            ? string.Empty
            : $"⚠ 設定した保存先「{AppDataPaths.ToDisplayPath(BackupHealth!.ConfiguredFolderPath)}」を使用できないため、"
              + $"上記の既定の場所に保存しています。{BackupHealth!.BackupFolderFallbackReason}"
              + "設定画面（F5）でバックアップ先を確認し、指定し直してください。";

    /// <summary>
    /// 共有モードでのみ表示する「最終実施PC」の表示テキスト（Issue #1689）。
    /// ローカルモードでは自PCしか実施し得ないため表示しない
    /// </summary>
    public string LastBackupMachineText =>
        $"最終実施PC: {(string.IsNullOrWhiteSpace(BackupHealth?.LastSuccessMachineName) ? "-" : BackupHealth!.LastSuccessMachineName)}";

    /// <summary>
    /// バックアップ先の最終変更の表示テキスト（Issue #2264）
    /// </summary>
    /// <remarks>
    /// バックアップ先は共有 DB に保存され全 PC に効くため、いつ変わったかを常に示す。
    /// 変更した PC 名は「最終実施PC」（#1689）と同じく共有モードのときだけ載せる（ローカルモードでは自 PC しか変更し得ない）。
    /// 記録が無いのは、Issue #2264 より前に設定した（またはまだ変更していない）場合。
    /// </remarks>
    public string BackupPathChangeText
    {
        get
        {
            var changedAt = BackupHealth?.BackupPathChangedAt;
            if (changedAt == null)
            {
                return "バックアップ先の最終変更: 記録なし（設定画面（F5）で変更すると表示されます）";
            }

            var machine = BackupHealth?.BackupPathChangedMachineName;
            var machineText = IsSharedMode
                ? $"（変更したPC: {(machine is null || string.IsNullOrWhiteSpace(machine) ? "-" : machine)}）"
                : string.Empty;
            return $"バックアップ先の最終変更: {DisplayFormatters.FormatDateTime(changedAt.Value)}{machineText}";
        }
    }

    /// <summary>
    /// 共有モードでのみ表示する「最終VACUUM」の表示テキスト（Issue #1689）
    /// </summary>
    public string LastVacuumText
    {
        get
        {
            var date = BackupHealth?.LastVacuumDate;
            var machine = BackupHealth?.LastVacuumMachineName;
            if (date == null)
            {
                return "最終最適化(VACUUM): 未実行";
            }

            var machineText = string.IsNullOrWhiteSpace(machine) ? string.Empty : $"（実施PC: {machine}）";
            return $"最終最適化(VACUUM): {DisplayFormatters.FormatDate(date)}{machineText}";
        }
    }

    /// <summary>
    /// 共有モードかどうか（PC名関連の表示切り替えに使用）
    /// </summary>
    public bool IsSharedMode => _databaseInfo.IsSharedMode;

    partial void OnBackupHealthChanged(BackupHealthInfo? value)
    {
        OnPropertyChanged(nameof(LastBackupSuccessText));
        OnPropertyChanged(nameof(IsBackupStale));
        OnPropertyChanged(nameof(BackupHealthIcon));
        OnPropertyChanged(nameof(BackupGenerationText));
        OnPropertyChanged(nameof(BackupFreeSpaceText));
        OnPropertyChanged(nameof(BackupFolderText));
        // Issue #1924: 保存先の退避表示も BackupHealth から導出するため、ここで通知する
        OnPropertyChanged(nameof(IsBackupFolderFallback));
        OnPropertyChanged(nameof(BackupFolderFallbackText));
        OnPropertyChanged(nameof(LastBackupMachineText));
        OnPropertyChanged(nameof(LastVacuumText));
        OnPropertyChanged(nameof(BackupPathChangeText));
    }

    /// <summary>
    /// バックアップ健全性情報を読み込む（Issue #1689）
    /// </summary>
    /// <remarks>
    /// フォルダ走査と空き容量取得は同期I/Oで、共有モードでは SMB 越しになるため
    /// Task.Run でUIスレッドから退避する（接続テストと同じ方針）。
    /// </remarks>
    [RelayCommand]
    public async Task LoadBackupHealthAsync()
    {
        BackupHealth = await Task.Run(() => _backupHealthService.GetHealthAsync());
    }

    public SystemManageViewModel(
        BackupService backupService,
        ISettingsRepository settingsRepository,
        INavigationService navigationService,
        OperationLogger operationLogger,
        ISafeFileLauncher safeFileLauncher,
        IDatabaseInfo databaseInfo,
        IStaffAuthService staffAuthService,
        IBackupHealthService backupHealthService,
        IDialogService dialogService)
    {
        _backupService = backupService;
        _settingsRepository = settingsRepository;
        _navigationService = navigationService;
        _operationLogger = operationLogger;
        _safeFileLauncher = safeFileLauncher;
        _databaseInfo = databaseInfo;
        _staffAuthService = staffAuthService;
        _backupHealthService = backupHealthService;
        _dialogService = dialogService;
    }

    /// <summary>
    /// 接続診断ダイアログを開く（Issue #1690）
    /// </summary>
    /// <remarks>
    /// Issue #1686 の「接続をテスト」（DB の到達性・書込可否のみ）を置き換える。
    /// 到達性と書込権限は接続診断の項目 1・2 に内包されるため機能は後退せず、
    /// ICカードリーダー・バックアップ保存先・空き容量まで一度に確認できる。
    /// 似た2つのボタンが並ぶ混乱を避けるため、片方だけを残している。
    /// </remarks>
    [RelayCommand]
    public void OpenConnectionDiagnostics()
    {
        _navigationService.ShowDialog<Views.Dialogs.ConnectionDiagnosticsDialog>();
    }

    partial void OnSelectedBackupChanged(BackupFileInfo? value)
    {
        OnPropertyChanged(nameof(HasSelectedBackup));
        RestoreCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// バックアップ一覧を読み込む
    /// </summary>
    [RelayCommand]
    public Task LoadBackupsAsync() => LoadBackupsInternalAsync(announceCount: true);

    // Issue #1417: 件数を StatusMessage に書き戻すかを呼び出し側で制御できるよう分離。
    // バックアップ作成直後の呼び出しでは announceCount=false を指定し、
    // 直前に設定した完了メッセージ「バックアップを作成しました: ...」を上書きしないようにする。
    internal async Task LoadBackupsInternalAsync(bool announceCount)
    {
        using (BeginBusy("バックアップ一覧を読み込み中..."))
        {
            try
            {
                var files = await _backupService.GetBackupFilesAsync();
                BackupFiles.Clear();
                foreach (var file in files)
                {
                    BackupFiles.Add(file);
                }

                // Issue #1689: 一覧と健全性表示（世代数・空き容量）は同じフォルダの状態を映すため、
                // 一覧を読み直すタイミングで必ず健全性も更新する（手動バックアップ直後もここを通る）。
                await LoadBackupHealthAsync();

                if (announceCount)
                {
                    if (BackupFiles.Count == 0)
                    {
                        SetStatus("バックアップファイルが見つかりません", false);
                    }
                    else
                    {
                        SetStatus($"{BackupFiles.Count}件のバックアップが見つかりました", false);
                    }
                }
            }
            catch (Exception ex)
            {
                // 技術的詳細はログへ。UI には 3 要素のユーザー向け文言を表示（Issue #1614）。
                ErrorDialogHelper.LogException(ex, "バックアップ一覧の取得");
                SetStatus(ExceptionMessageFormatter.ToUserMessage(ex, "バックアップ一覧の取得"), true);
            }
        }
    }

    /// <summary>
    /// 手動バックアップを作成
    /// </summary>
    [RelayCommand]
    public async Task CreateBackupAsync()
    {
        // 自動バックアップと同じフォルダをデフォルトに設定
        var settings = await _settingsRepository.GetAppSettingsAsync();
        var defaultBackupFolder = !string.IsNullOrEmpty(settings.BackupPath)
            ? settings.BackupPath
            : PathValidator.GetDefaultBackupPath();

        var dialog = new SaveFileDialog
        {
            Filter = "データベースファイル (*.db)|*.db",
            DefaultExt = ".db",
            // Issue #1813: 世代の間引きはファイル名末尾のタイムスタンプを
            // BackupService.BackupTimestampFormat / InvariantCulture で解析する。
            // 書式・カルチャを書き込み側と揃えないと、既定カレンダーが西暦でない環境で
            // 解析結果が実際の作成日時とずれ、保持件数の並び順が壊れる。
            FileName = $"backup_manual_{DateTime.Now.ToString(BackupService.BackupTimestampFormat, CultureInfo.InvariantCulture)}.db",
            Title = "バックアップファイルの保存先を選択",
            InitialDirectory = Directory.Exists(defaultBackupFolder) ? defaultBackupFolder : null
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        await CreateBackupCoreAsync(dialog.FileName);
    }

    // Issue #1417: SaveFileDialog はテスト不能 (UI スレッド要求) のため、
    // バックアップ本体処理を internal メソッドに抽出してテスト可能化する。
    internal async Task CreateBackupCoreAsync(string backupFilePath)
    {
        using (BeginBusy("バックアップを作成中..."))
        {
            try
            {
                // Issue #1361: UI スレッドから sync 呼び出しは LeaseConnection の UI スレッドガード (#1281) に抵触するため、
                // Task.Run で委譲する CreateBackupAsync を使用する。
                // Issue #2304: 手動バックアップは成功日時も記録する CreateManualBackupAsync を通す
                // （記録しないと BackupStale 警告が案内どおりに実行しても消えない）。
                // リストア前バックアップ（ExecuteRestoreAsync）は記録しない CreateBackupAsync のまま。
                var success = await _backupService.CreateManualBackupAsync(backupFilePath);
                if (success)
                {
                    LastBackupFile = backupFilePath;
                    SetStatus($"バックアップを作成しました: {Path.GetFileName(backupFilePath)}", false);

                    // Issue #1302: 監査ログ記録
                    // Issue #2130: 記録の失敗を作成の失敗として通知せず、一覧の再読込まで進む
                    // （TryLogBackupAsync の remarks 参照）
                    await TryLogBackupAsync(backupFilePath);

                    // Issue #1417: バックアップ一覧を更新するが、件数表示で完了メッセージを上書きしない
                    await LoadBackupsInternalAsync(announceCount: false);
                }
                else
                {
                    SetStatus("バックアップの作成に失敗しました。保存先の空き容量や書き込み権限を確認してから再度実行してください。", true);
                }
            }
            catch (Exception ex)
            {
                // 技術的詳細はログへ。UI には 3 要素のユーザー向け文言を表示（Issue #1614）。
                ErrorDialogHelper.LogException(ex, "バックアップの作成");
                SetStatus(ExceptionMessageFormatter.ToUserMessage(ex, "バックアップの作成"), true);
            }
        }
    }

    /// <summary>
    /// 選択したバックアップからリストア
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRestore))]
    public async Task RestoreAsync()
    {
        if (SelectedBackup == null)
        {
            SetStatus("リストアするバックアップを選択してください", true);
            return;
        }

        // Issue #1761: 一覧の選択（SelectedItem="{Binding SelectedBackup}" は TwoWay）を
        // 「操作対象の識別子」として await をまたいで参照しない。リストアするのは
        // **ボタンを押した時点で選択されていたファイル**であり、その後の選択状態には依存しない。
        // 処理中オーバーレイはマウス入力しか塞がないため、リストア前バックアップの作成中
        // （共有フォルダー上では数十秒かかり得る）にキーボード操作で選択が動くと、
        // 確認ダイアログで名指ししたファイルとは別のバックアップで DB を上書きし得た。
        // 選択が外れた場合は SelectedBackup.FilePath が NullReferenceException になる。
        var targetBackupPath = SelectedBackup.FilePath;
        var targetBackupFileName = SelectedBackup.FileName;
        var targetBackupCreatedAt = SelectedBackup.CreatedAt;

        // Issue #1705: DB リストアは全レコード（台帳・残高・職員・カード）を置換する破壊的操作のため、
        // 単一台帳行の削除（#635）と同様に職員認証を必須とする。認可の非対称性
        // （1 行削除には認証を課すのに DB 全体置換は無認証）を解消する。
        using var authResult = (await _staffAuthService.RequestAuthenticationAsync("データベースのリストア"))?.Enter();
        if (authResult == null)
        {
            SetStatus("リストアには職員認証が必要です。認証がキャンセルされたため、リストアを中止しました。", false);
            return;
        }

        // 確認ダイアログ
        // Issue #1108: 共有モード時は他PCの終了を促す警告を追加
        var sharedModeWarning = _backupService.IsSharedMode
            ? "【重要】共有モードで使用中のため、リストア前にすべてのPCでアプリケーションを終了してください。\n" +
              "他のPCが接続中の場合、リストアは実行できません。\n\n"
            : "";

        // Issue #1793: リストア経路の入口の確認も IDialogService 経由にする。
        // MessageBox 直呼びのままだと、この確認で単体テストが実モーダルに入って止まり、
        // **スコープ内側の続行確認（本 Issue の対象）へ到達するテストが書けない**。
        var result = _dialogService.ShowWarningConfirmation(
            $"以下のバックアップからデータを復元します。\n\n" +
            $"ファイル: {targetBackupFileName}\n" +
            $"作成日時: {DisplayFormatters.FormatTimestamp(targetBackupCreatedAt)}\n\n" +
            sharedModeWarning +
            $"現在のデータは上書きされます。\n" +
            $"（復元前に現在のデータは自動バックアップされます）\n\n" +
            $"続行しますか？",
            "リストアの確認");

        if (!result)
        {
            return;
        }

        var (outcome, fallbackNotice) = await ExecuteRestoreAsync(targetBackupPath);

        // プログレスバーを非表示にしてから再起動を促すダイアログを表示
        NotifyRestoreCompleted(outcome, fallbackNotice);
    }

    private bool CanRestore() => SelectedBackup != null;

    /// <summary>
    /// バックアップフォルダを開く
    /// </summary>
    [RelayCommand]
    public void OpenBackupFolder()
    {
        if (BackupFiles.Count == 0)
        {
            SetStatus(
                "バックアップが 1 件もないため、フォルダを特定できません。" +
                "「バックアップを作成」を実行してからお試しください。",
                true);
            return;
        }

        // Issue #1465: ISafeFileLauncher 経由で explorer.exe を直接起動
        var folder = Path.GetDirectoryName(BackupFiles[0].FilePath);
        var result = _safeFileLauncher.LaunchFolder(folder ?? string.Empty);
        if (!result.Success)
        {
            SetStatus(result.ErrorMessage, true);
        }
    }

    /// <summary>
    /// 外部バックアップファイルからリストア
    /// </summary>
    [RelayCommand]
    public async Task RestoreFromFileAsync()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "データベースファイル (*.db)|*.db|すべてのファイル (*.*)|*.*",
            DefaultExt = ".db",
            Title = "リストアするバックアップファイルを選択"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        await RestoreFromFileCoreAsync(dialog.FileName);
    }

    // Issue #2130: OpenFileDialog はテスト不能 (UI スレッド要求) のため、ファイル選択より後ろを
    // internal メソッドに抽出してテスト可能化する（CreateBackupCoreAsync と同じ形、Issue #1417）。
    internal async Task RestoreFromFileCoreAsync(string sourceFilePath)
    {
        // Issue #1705: 外部ファイルからのリストアも DB 全体を置換する破壊的操作のため、
        // 選択バックアップからのリストアと同様に職員認証を必須とする。
        using var authResult = (await _staffAuthService.RequestAuthenticationAsync("データベースのリストア"))?.Enter();
        if (authResult == null)
        {
            SetStatus("リストアには職員認証が必要です。認証がキャンセルされたため、リストアを中止しました。", false);
            return;
        }

        // 確認ダイアログ
        // Issue #1108: 共有モード時は他PCの終了を促す警告を追加
        var sharedModeWarning2 = _backupService.IsSharedMode
            ? "【重要】共有モードで使用中のため、リストア前にすべてのPCでアプリケーションを終了してください。\n" +
              "他のPCが接続中の場合、リストアは実行できません。\n\n"
            : "";

        // Issue #1793: リストア経路の入口の確認も IDialogService 経由にする。
        // MessageBox 直呼びのままだと、この確認で単体テストが実モーダルに入って止まり、
        // **スコープ内側の続行確認（本 Issue の対象）へ到達するテストが書けない**。
        var result = _dialogService.ShowWarningConfirmation(
            $"以下のファイルからデータを復元します。\n\n" +
            $"ファイル: {Path.GetFileName(sourceFilePath)}\n\n" +
            sharedModeWarning2 +
            $"現在のデータは上書きされます。\n" +
            $"（復元前に現在のデータは自動バックアップされます）\n\n" +
            $"続行しますか？",
            "リストアの確認");

        if (!result)
        {
            return;
        }

        var (outcome, fallbackNotice) = await ExecuteRestoreAsync(sourceFilePath);

        // プログレスバーを非表示にしてから再起動を促すダイアログを表示
        NotifyRestoreCompleted(outcome, fallbackNotice);

        if (outcome != RestoreOutcome.NotRestored)
        {
            // バックアップ一覧を更新
            // Issue #2130: 件数表示で完了メッセージ（記録の失敗時は「やり直さないでください」の案内）を
            // 上書きしない（バックアップ作成の Issue #1417 と同じ判断）。件数告知ありの LoadBackupsAsync だと、
            // ダイアログを閉じた後のステータス欄には「N件のバックアップが見つかりました」だけが残っていた。
            await LoadBackupsInternalAsync(announceCount: false);
        }
    }

    /// <summary>
    /// リストアの結果（Issue #2130）
    /// </summary>
    /// <remarks>
    /// 「DB を置き換えたか」と「操作ログへ記録できたか」は別の事実であり、bool 1 つに畳むと
    /// 後者の失敗が前者の失敗として扱われる（修正前の欠陥）。置き換えていない場合に
    /// 記録の成否は意味を持たないため、3 値で表して食い違った組み合わせを表現できなくする。
    /// </remarks>
    internal enum RestoreOutcome
    {
        /// <summary>リストアしていない（キャンセル・失敗・例外）</summary>
        NotRestored,

        /// <summary>DB を置き換え、操作ログへも記録した</summary>
        Restored,

        /// <summary>DB を置き換えたが、操作ログへの記録に失敗した</summary>
        RestoredWithoutAuditLog
    }

    /// <summary>
    /// リストアの本体（リストア前バックアップ → 置き換え → 監査ログ記録）を実行する。
    /// 選択したバックアップからのリストアと外部ファイルからのリストアで共通。
    /// </summary>
    /// <remarks>
    /// Issue #2130: 2 つの経路は同じ本体を別々に書き写しており、監査ログ記録の失敗が
    /// 成功表示を上書きする欠陥も 2 か所に同じ形で入っていた。直すなら片方だけ直す日が来るため
    /// 1 か所へ寄せる（Issue #1763「同じ判断を配らない」）。
    /// </remarks>
    /// <param name="sourcePath">リストア元のバックアップファイルのパス（呼び出し元で確定済みの値）</param>
    /// <returns>
    /// 結果と、リストア前バックアップを設定とは別の場所へ退避したときの案内（完了ダイアログと失敗時のステータスに添える。退避していなければ空文字）
    /// </returns>
    private async Task<(RestoreOutcome Outcome, string FallbackNotice)> ExecuteRestoreAsync(string sourcePath)
    {
        var fallbackNotice = string.Empty;
        using (BeginBusy("リストア中..."))
        {
            try
            {
                // Issue #2269: リストア元を一時コピーへ取り込んで検証してから、リストア前バックアップを作る。
                // 検証に合格しないファイルでは何も書き換えない（リストア前バックアップも作らない）。
                // ヘッダだけでなく、整合性・トリガー／ビュー等の有無・スキーマの版まで見る（BackupService.PrepareRestoreSource）。
                // 置き換えは検証に合格した一時コピーから行う（検証後にリストア元を差し替えられても、検証していない内容で置き換えない）。
                // 一時コピーはこのメソッドを抜けるときに削除する。
                using var prepared = await _backupService.PrepareRestoreSourceAsync(sourcePath);
                if (!prepared.IsValid)
                {
                    SetStatus(prepared.UserMessage, true);
                    return (RestoreOutcome.NotRestored, fallbackNotice);
                }

                // リストア前に現在のDBをバックアップ
                // Issue #1361: UI スレッドから sync 呼び出しは LeaseConnection の UI スレッドガード (#1281) に抵触するため、
                // Task.Run で委譲する CreateBackupAsync を使用する
                bool backupSuccess;
                (backupSuccess, fallbackNotice) = await CreatePreRestoreBackupAsync();
                if (!backupSuccess)
                {
                    // バックアップ失敗時はユーザーに確認
                    //
                    // Issue #1793: この確認は BeginBusy("リストア中...") スコープの内側にある。
                    // スコープの前へ移すことはできない（直前の CreateBackupAsync の結果を見て
                    // 初めて必要性が決まる）ため、SuspendBusy で一時中断してから表示する。
                    // 中断しないと全面オーバーレイと「リストア中...」のプログレスバーが
                    // ダイアログの背後で回り続け、職員は 6 年保存の台帳 DB を上書きするか否かの
                    // 決定を「処理が続いているのか分からない」状態で迫られる。
                    bool continueWithoutBackup;
                    using (SuspendBusy())
                    {
                        continueWithoutBackup = _dialogService.ShowWarningConfirmation(
                            "現在のデータのバックアップに失敗しました。\n" +
                            "バックアップなしでリストアを続行しますか？",
                            "警告");
                    }
                    if (!continueWithoutBackup)
                    {
                        SetStatus("リストアをキャンセルしました", false);
                        return (RestoreOutcome.NotRestored, fallbackNotice);
                    }
                }

                // リストア実行
                // Issue #1809: 同期版は内部で DbContext.SuspendConnections（接続セマフォの同期取得）を呼び、
                // UI スレッドから呼ぶと #1281 のガードで常に失敗する。CreateBackupAsync と同じく
                // Task.Run で委譲する非同期版を使う
                var restoreSuccess = await _backupService.RestoreFromPreparedSourceAsync(prepared);
                if (!restoreSuccess)
                {
                    SetStatus(BuildRestoreFailedMessage(_backupService.IsSharedMode) + fallbackNotice, true);
                    return (RestoreOutcome.NotRestored, fallbackNotice);
                }

                // Issue #1302: 監査ログ記録 (リストア後の新DB上に痕跡を残す)
                // Issue #2130: 記録の失敗をリストアの失敗として catch へ流さない（TryLogRestoreAsync の remarks 参照）
                if (await TryLogRestoreAsync(sourcePath))
                {
                    SetStatus("リストアが完了しました。アプリケーションを再起動してください。", false);
                    return (RestoreOutcome.Restored, fallbackNotice);
                }

                // リストアは成功しているのでエラー表示（赤）にはしない。やり直さないことだけを添える
                SetStatus(
                    "リストアが完了しました。アプリケーションを再起動してください。" +
                    "（操作ログへの記録には失敗しましたが、リストアはやり直さないでください）",
                    false);
                return (RestoreOutcome.RestoredWithoutAuditLog, fallbackNotice);
            }
            catch (Exception ex)
            {
                // 技術的詳細はログへ。UI には 3 要素のユーザー向け文言を表示（Issue #1614）。
                ErrorDialogHelper.LogException(ex, "リストア");
                SetStatus(ExceptionMessageFormatter.ToUserMessage(ex, "リストア") + fallbackNotice, true);
                return (RestoreOutcome.NotRestored, fallbackNotice);
            }
        }
    }

    /// <summary>
    /// リストアの置き換えが失敗した（<c>RestoreFromPreparedSourceAsync</c> が <c>false</c> を返した）ときの案内
    /// </summary>
    /// <remarks>
    /// <para>
    /// Issue #1108: 共有モード時は他の PC の接続が原因の可能性を示す。
    /// </para>
    /// <para>
    /// Issue #2379: 置き換えの直前に一時コピーの採番（<c>sqlite_sequence</c>）を書き込めないと（ディスク不足等）、
    /// 書きかけの一時コピーで置き換えないようリストアを中止する。共有モードではこの時点で他の PC の接続が無いことを
    /// 確かめ終えており、通常モードの「別のバックアップファイルを選ぶ」も空き不足には効かないため、
    /// 両方の文言に一時フォルダーの空き容量の可能性と、空きを作ってからやり直す案内を加える。
    /// </para>
    /// </remarks>
    internal static string BuildRestoreFailedMessage(bool isSharedMode) => isSharedMode
        ? "リストアに失敗しました。他のPCでアプリケーションが起動中か、このPCのディスク（一時フォルダーのあるドライブ。通常は C ドライブ）の空き容量が不足している可能性があります。" +
          "すべてのPCでアプリケーションを終了し、ディスクの空きを作ってから再度お試しください。"
        : "リストアに失敗しました。バックアップファイルが破損しているか、データベースが使用中か、ディスク（一時フォルダーのあるドライブ。通常は C ドライブ）の空き容量が不足している可能性があります。" +
          "別のバックアップファイルを選ぶか、アプリケーションを再起動するか、ディスクの空きを作ってから再度お試しください。";

    /// <summary>
    /// リストアの完了を通知する（<see cref="ExecuteRestoreAsync"/> の処理中スコープを閉じた後に呼ぶ）
    /// </summary>
    /// <remarks>
    /// Issue #2130: 操作ログへの記録に失敗した場合は、完了ダイアログを警告へ切り替えて
    /// <see cref="RestoreAuditLogFailureNotice"/> を添える。リストアの再実行は無害ではない
    /// （別のバックアップ、または同じバックアップでも以後の入力ごと 6 年保存の台帳 DB を上書きし得る）ため、
    /// エクスポート（Issue #2111。再実行が無害なので通知しない）とは扱いを分け、
    /// インポート（Issue #1741。再実行が二重登録を招くので「再実行しない」と案内する）に揃える。
    /// </remarks>
    private void NotifyRestoreCompleted(RestoreOutcome outcome, string fallbackNotice)
    {
        var completionMessage =
            "リストアが完了しました。\n\n" +
            "変更を反映するには、アプリケーションを再起動してください。" +
            (fallbackNotice.Length > 0 ? "\n\n" + fallbackNotice : string.Empty);

        switch (outcome)
        {
            case RestoreOutcome.Restored:
                _navigationService.ShowInformation(completionMessage, "リストア完了");
                break;
            case RestoreOutcome.RestoredWithoutAuditLog:
                _navigationService.ShowWarning(
                    completionMessage + RestoreAuditLogFailureNotice,
                    "リストア完了（操作ログ記録の失敗あり）");
                break;
        }
    }

    /// <summary>
    /// リストアの監査ログ記録に失敗したときに完了ダイアログへ添える案内（Issue #2130）
    /// </summary>
    /// <remarks>
    /// 「何が」＝操作ログへの記録に失敗、「なぜ」＝データベースは置き換え済み（リストア自体は完了）、
    /// 「どうすれば」＝リストアをやり直さない／監査記録が必要なら管理者へ連絡、の3要素で構成する
    /// （インポートの <c>DataExportImportViewModel.AuditLogFailureNotice</c>、Issue #1741 と同じ構成）。
    /// </remarks>
    internal const string RestoreAuditLogFailureNotice =
        "\n\n※リストアは完了していますが、操作ログへの記録に失敗しました。"
        + "データベースは選択したファイルの内容に置き換わっているため、リストアをやり直さないでください。"
        + "監査記録が必要な場合はシステム管理者へ連絡してください。";

    /// <summary>
    /// リストアの監査ログを記録する。記録に失敗しても例外は伝播させず false を返す（Issue #2130）
    /// </summary>
    /// <remarks>
    /// 監査ログ記録は DB の置き換えが確定した後の後処理であり、ここでの失敗を
    /// <see cref="ExecuteRestoreAsync"/> の catch へ流すと、置き換え済みのリストアが
    /// 「リストアに失敗しました」系の文言で通知される一方、再起動を促す完了ダイアログも出て、
    /// 職員は成功と失敗のどちらを信じればよいか判断できない。
    /// 「コミット確定後の後処理を、成否の判定に巻き込まない」（Issue #1805）に従う。
    /// <see cref="OperationLogger.LogRestoreAsync"/> は内部で例外を握りつぶさないため、
    /// 共有モードで他 PC が DB をロックしていると SQLITE_BUSY が実際に送出される。
    /// </remarks>
    /// <returns>記録できたら true、失敗したら false</returns>
    private async Task<bool> TryLogRestoreAsync(string sourcePath)
    {
        try
        {
            await _operationLogger.LogRestoreAsync(sourcePath);
            return true;
        }
        catch (Exception ex)
        {
            // 無言で握りつぶさない。技術的詳細はログへ、ユーザーへは呼び出し元が案内する。
            ErrorDialogHelper.LogException(ex, "リストアの操作ログ記録");
            return false;
        }
    }

    /// <summary>
    /// バックアップ作成の監査ログを記録する。記録に失敗しても例外は伝播させない（Issue #2130）
    /// </summary>
    /// <remarks>
    /// 監査ログ記録はバックアップファイルの作成が確定した後の後処理であり、ここでの失敗を
    /// <see cref="CreateBackupCoreAsync"/> の catch へ流すと、作成済みのバックアップが
    /// 「バックアップの作成に失敗しました」と通知され、直後の一覧の再読込も飛ばされて
    /// 作ったファイルが一覧に出ない。職員は作り直し、同じ時点の世代が重複する。
    /// <para>
    /// 記録の成否を職員へ通知しないのは、エクスポート（<c>DataExportImportViewModel.TryLogExportAsync</c>、
    /// Issue #2111）と同じ判断。作成済みのファイルは一覧に出ており、案内すべき復旧行動が無い。
    /// リストア（<see cref="TryLogRestoreAsync"/>）は再実行が台帳 DB を上書きし得るので案内する。
    /// </para>
    /// </remarks>
    private async Task TryLogBackupAsync(string backupFilePath)
    {
        try
        {
            await _operationLogger.LogBackupAsync(backupFilePath);
        }
        catch (Exception ex)
        {
            // 無言で握りつぶさない。技術的詳細は本番のログファイルへ残す。
            ErrorDialogHelper.LogException(ex, "バックアップ作成の操作ログ記録");
        }
    }

    /// <summary>
    /// リストア前バックアップを作る。設定した保存先に保存できなければ、既定の場所へ退避する
    /// </summary>
    /// <remarks>
    /// Issue #2531: 保存先の解決は自動バックアップと同じ <see cref="BackupService.ResolveBackupFolderDetailAsync"/> に寄せる。
    /// 以前はここで独自にフォルダーを作ろうとして例外になり、共有フォルダーを失った復旧の場面でリストアそのものが中止されていた。
    /// 解決の検査は小さなファイルを書けるかまでしか見ないので、実際の保存に失敗したとき（空きが足りない・直後に切断された等）も既定の場所で試し直す。
    /// </remarks>
    /// <returns>保存できたか（<c>false</c> はどこにも保存できなかった）と、退避したときの案内（退避していなければ空文字）</returns>
    private async Task<(bool Saved, string FallbackNotice)> CreatePreRestoreBackupAsync()
    {
        var defaultFolder = PathValidator.GetDefaultBackupPath();
        string folder;
        string? fallbackCause;
        try
        {
            var resolution = await _backupService.ResolveBackupFolderDetailAsync();
            folder = resolution.EffectiveFolderPath;
            fallbackCause = resolution.IsFallback
                ? $"設定したバックアップ先『{AppDataPaths.ToDisplayPath(resolution.ConfiguredFolderPath)}』を使用できないため"
                : null;
        }
        catch (Exception ex)
        {
            // データベースの一部が壊れて設定だけを読めないことがある。台帳の写しは作れることがあるので、退避をあきらめない
            ErrorDialogHelper.LogException(ex, "リストア前バックアップの保存先の決定");
            folder = defaultFolder;
            fallbackCause = "バックアップ先の設定を読めなかったため";
        }

        var filePath = BuildPreRestoreBackupPath(folder);
        var saved = await _backupService.CreateBackupAsync(filePath);
        if (!saved && fallbackCause == null && !string.Equals(folder, defaultFolder, StringComparison.OrdinalIgnoreCase))
        {
            fallbackCause = $"設定したバックアップ先『{AppDataPaths.ToDisplayPath(folder)}』に保存できなかったため";
            filePath = BuildPreRestoreBackupPath(defaultFolder);
            saved = await _backupService.CreateBackupAsync(filePath);
        }

        var fallbackNotice = saved && fallbackCause != null
            ? $"※{fallbackCause}、復元前のデータは『{AppDataPaths.ToDisplayPath(filePath)}』に保存しました。" +
              "設定画面（F5）でバックアップ先を確認してください。"
            : string.Empty;

        return (saved, fallbackNotice);
    }

    /// <remarks>
    /// Issue #1813: 書式・カルチャは自動バックアップ（BackupService）と揃える。
    /// 保持件数の間引きが ResolveBackupTimestamp でこの名前を解析するため。
    /// </remarks>
    private static string BuildPreRestoreBackupPath(string folder) => Path.Combine(
        folder,
        $"backup_pre_restore_{DateTime.Now.ToString(BackupService.BackupTimestampFormat, CultureInfo.InvariantCulture)}.db");

    /// <summary>
    /// ステータスメッセージを設定
    /// </summary>
    private void SetStatus(string message, bool isError)
    {
        StatusMessage = message;
        IsStatusError = isError;
    }

    /// <summary>
    /// 操作ログダイアログを開く
    /// </summary>
    [RelayCommand]
    public void OpenOperationLog()
    {
        _navigationService.ShowDialog<Views.Dialogs.OperationLogDialog>();
    }

    /// <summary>
    /// 同一とみなす駅・バス停の設定ダイアログを開く（Issue #1905）
    /// </summary>
    /// <remarks>
    /// F6 の各セクションは <c>Grid</c> の固定行に並んでおり、リストアの一覧が伸縮行を
    /// 占めているため、編集 UI をこの画面へ直接差し込むと縦幅が足りなくなる。
    /// 接続診断・操作ログと同じく専用ダイアログへ委ねる。
    /// </remarks>
    [RelayCommand]
    public void OpenTransferStationGroups()
    {
        _navigationService.ShowDialog<Views.Dialogs.TransferStationGroupDialog>();
    }
}
