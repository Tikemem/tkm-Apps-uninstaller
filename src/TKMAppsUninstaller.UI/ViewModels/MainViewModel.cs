using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using TKMAppsUninstaller.Core.Models;
using TKMAppsUninstaller.Core.Scanning;
using TKMAppsUninstaller.Core.Uninstallation;
using TKMAppsUninstaller.Core.Utils;
using TKMAppsUninstaller.UI.Services;

namespace TKMAppsUninstaller.UI.ViewModels;

public class MainViewModel : ObservableObject
{
    private readonly CompositeAppScanner _scanner = new();
    private readonly UninstallationService _uninstaller = new();
    private readonly LeftoverScanner _leftoverScanner = new();
    private readonly AppUpdateScanner _updateScanner = new();
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private List<InstalledApp> _cachedInstalledApps = new();

    private string _searchQuery = string.Empty;
    private string _selectedCategory = "Usuário";
    private string _selectedSort = "Nome ↑";
    private string _statusText = string.Empty;
    private bool _isBusy;
    private bool _isDarkTheme = false;
    private bool _isAllSelected;
    private bool _showProgress;
    private bool _isScanning;
    private int _progressCurrent;
    private int _progressMax;
    private string _registryEngineStatus = "Aguardando";
    private string _storeEngineStatus = "Aguardando";
    private string _extensionEngineStatus = "Aguardando";
    private LeftoversViewModel? _currentLeftoversVm;
    private bool _showLeftoversDialog;
    private bool _isUpdateMode;

    public LocalizationService Loc => LocalizationService.Instance;

    public ObservableCollection<AppItemViewModel> Apps { get; } = new();
    public ICollectionView FilteredApps { get; }

    public IReadOnlyList<string> SortOptions => new[]
    {
        Loc["SortNameAsc"],
        Loc["SortNameDesc"],
        Loc["SortSizeDesc"],
        Loc["SortDateDesc"]
    };

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
            {
                FilteredApps.Refresh();
                OnPropertyChanged(nameof(VisibleAppsCountText));
                UpdateSelectionStats();
            }
        }
    }

    public string SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (SetProperty(ref _selectedCategory, value))
            {
                OnPropertyChanged(nameof(CategoryHeaderTitle));
                FilteredApps.Refresh();
                OnPropertyChanged(nameof(VisibleAppsCountText));
                UpdateSelectionStats();

                if (_isUpdateMode && value != "Atualizações")
                {
                    _ = LoadAppsAsync();
                }
            }
        }
    }

    public string SelectedSort
    {
        get => _selectedSort;
        set
        {
            if (SetProperty(ref _selectedSort, value))
            {
                ApplySorting();
                SaveSettings();
            }
        }
    }

    public string CategoryHeaderTitle => SelectedCategory switch
    {
        "Programas" => Loc["CategoryProgramsTitle"],
        "Usuário" => Loc["CategoryUserTitle"],
        "Sistema" => Loc["CategorySystemTitle"],
        "Apps da Loja" => Loc["CategoryStoreTitle"],
        "Remover Extensão" => Loc["CategoryExtensionTitle"],
        "Atualizações" => Loc["CategoryUpdatesTitle"],
        _ => Loc["CategoryAllTitle"]
    };

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public bool IsUpdateMode
    {
        get => _isUpdateMode;
        private set => SetProperty(ref _isUpdateMode, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set => SetProperty(ref _isBusy, value);
    }

    public bool IsDarkTheme
    {
        get => _isDarkTheme;
        set
        {
            if (_isDarkTheme == value) return;

            _isDarkTheme = value;

            // Swap the resource dictionary first so listeners reading theme brushes
            // (for example the window title bar) already see the new colors.
            ApplyTheme(value);

            OnPropertyChanged(nameof(IsDarkTheme));
            SaveSettings();
        }
    }

    public bool IsAllSelected
    {
        get => _isAllSelected;
        set
        {
            if (SetProperty(ref _isAllSelected, value))
            {
                foreach (var item in FilteredApps.Cast<AppItemViewModel>())
                {
                    item.IsSelected = value;
                }
                UpdateSelectionStats();
            }
        }
    }

    public int ProgressCurrent
    {
        get => _progressCurrent;
        set => SetProperty(ref _progressCurrent, value);
    }

    public int ProgressMax
    {
        get => _progressMax;
        set => SetProperty(ref _progressMax, value);
    }

    public bool ShowProgress
    {
        get => _showProgress;
        set => SetProperty(ref _showProgress, value);
    }

    public bool IsScanning
    {
        get => _isScanning;
        private set => SetProperty(ref _isScanning, value);
    }

    public string RegistryEngineStatus
    {
        get => _registryEngineStatus;
        set => SetProperty(ref _registryEngineStatus, value);
    }

    public string StoreEngineStatus
    {
        get => _storeEngineStatus;
        set => SetProperty(ref _storeEngineStatus, value);
    }

    public string ExtensionEngineStatus
    {
        get => _extensionEngineStatus;
        set => SetProperty(ref _extensionEngineStatus, value);
    }

    public LeftoversViewModel? CurrentLeftoversVm
    {
        get => _currentLeftoversVm;
        set => SetProperty(ref _currentLeftoversVm, value);
    }

    public bool ShowLeftoversDialog
    {
        get => _showLeftoversDialog;
        set => SetProperty(ref _showLeftoversDialog, value);
    }

    // Stats
    private int _totalAppsCount;
    public int TotalAppsCount
    {
        get => _totalAppsCount;
        set => SetProperty(ref _totalAppsCount, value);
    }

    private int _selectedAppsCount;
    public int SelectedAppsCount
    {
        get => _selectedAppsCount;
        set => SetProperty(ref _selectedAppsCount, value);
    }

    private string _selectedSizeText = "0 B";
    public string SelectedSizeText
    {
        get => _selectedSizeText;
        set => SetProperty(ref _selectedSizeText, value);
    }

    public string VisibleAppsCountText
    {
        get
        {
            var count = FilteredApps.Cast<object>().Count();
            return $"{count} {Loc["CountApps"]}";
        }
    }

    // Commands
    public ICommand SelectCategoryCommand { get; }
    public ICommand UpdateAppsCommand { get; }
    public ICommand UpdateSelectedAppsCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand ToggleThemeCommand { get; }
    public ICommand AboutAppCommand { get; }
    public ICommand UninstallSingleAppCommand { get; }
    public ICommand QuietUninstallCommand { get; }
    public ICommand NormalUninstallCommand { get; }
    public ICommand ScanLeftoversCommand { get; }
    public ICommand OpenInstallLocationCommand { get; }
    public ICommand CloseLeftoversDialogCommand { get; }

    public MainViewModel()
    {
        // Load user settings
        var settings = UserSettingsService.Load();
        _isDarkTheme = settings.IsDarkTheme;
        if (!string.IsNullOrEmpty(settings.SelectedSort))
        {
            _selectedSort = settings.SelectedSort;
        }

        // Apply theme immediately on startup
        ApplyTheme(_isDarkTheme);

        // Language setup
        if (!string.IsNullOrEmpty(settings.LanguageCode))
        {
            foreach (var lang in Loc.AvailableLanguages)
            {
                if (lang.Code.Equals(settings.LanguageCode, StringComparison.OrdinalIgnoreCase))
                {
                    Loc.SelectedLanguage = lang;
                    break;
                }
            }
        }

        if (!SortOptions.Contains(_selectedSort))
        {
            _selectedSort = SortOptions[0];
        }

        Loc.PropertyChanged += (s, e) =>
        {
            OnPropertyChanged(nameof(CategoryHeaderTitle));
            OnPropertyChanged(nameof(Loc));
            OnPropertyChanged(nameof(SortOptions));
            OnPropertyChanged(nameof(VisibleAppsCountText));
            if (!SortOptions.Contains(_selectedSort))
            {
                _selectedSort = SortOptions[0];
                OnPropertyChanged(nameof(SelectedSort));
                ApplySorting();
            }
            SaveSettings();
        };

        FilteredApps = CollectionViewSource.GetDefaultView(Apps);
        FilteredApps.Filter = FilterAppPredicate;
        ApplySorting();

        SelectCategoryCommand = new RelayCommand(p =>
        {
            if (p is string cat) SelectedCategory = cat;
        });

        UpdateAppsCommand = new AsyncRelayCommand(UpdateAppsAsync);
        UpdateSelectedAppsCommand = new AsyncRelayCommand(UpdateSelectedAppsAsync, () => IsUpdateMode && !IsBusy && SelectedAppsCount > 0);
        ToggleThemeCommand = new RelayCommand(() => IsDarkTheme = !IsDarkTheme);
        AboutAppCommand = new RelayCommand(ShowAboutApp);
        RefreshCommand = new AsyncRelayCommand(LoadAppsAsync);
        UninstallSingleAppCommand = new AsyncRelayCommand(UninstallSingleAsync);
        QuietUninstallCommand = new AsyncRelayCommand(() => BatchUninstallAsync(quiet: true), () => !IsBusy && SelectedAppsCount > 0);
        NormalUninstallCommand = new AsyncRelayCommand(() => BatchUninstallAsync(quiet: false), () => !IsBusy && SelectedAppsCount > 0);
        ScanLeftoversCommand = new AsyncRelayCommand(ScanSelectedLeftoversAsync, () => !IsBusy && SelectedAppsCount > 0);
        OpenInstallLocationCommand = new RelayCommand(OpenInstallFolder);
        CloseLeftoversDialogCommand = new RelayCommand(() => ShowLeftoversDialog = false);

        _statusText = Loc["StatusScanning"];
        _ = LoadAppsAsync();
    }

    private void ShowAboutApp()
    {
        AppDialog.Info(
            Loc["AboutApp"],
            "TKM Apps Uninstaller\n\n" + Loc["AboutDescription"]);
    }

    private void SaveSettings()
    {
        UserSettingsService.Save(new UserSettings
        {
            IsDarkTheme = _isDarkTheme,
            LanguageCode = Loc.SelectedLanguage?.Code,
            SelectedSort = _selectedSort
        });
    }

    private bool FilterAppPredicate(object obj)
    {
        if (obj is not AppItemViewModel item) return false;

        switch (SelectedCategory)
        {
            case "Programas":
                // Programas instalados nunca incluem extensões nem itens
                // carregados pela lista de atualizações.
                if (item.Model.IsBrowserExtension || item.IsUpdateAvailable) return false;
                break;
            case "Usuário":
                if (item.Kind != AppKind.Win32Registry || item.Model.IsBrowserExtension || item.IsUpdateAvailable) return false;
                break;
            case "Sistema":
                if (item.Kind != AppKind.SystemComponent || item.IsUpdateAvailable) return false;
                break;
            case "Apps da Loja":
                if (item.Kind != AppKind.WindowsStoreApp || item.IsUpdateAvailable) return false;
                break;
            case "Remover Extensão":
                if (!item.Model.IsBrowserExtension || item.IsUpdateAvailable) return false;
                break;
            case "Atualizações":
                if (!item.IsUpdateAvailable || item.Model.IsBrowserExtension) return false;
                break;
            case "Todos":
            default:
                break;
        }

        if (string.IsNullOrWhiteSpace(SearchQuery)) return true;

        var q = SearchQuery.Trim();
        return item.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               item.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               (item.InstallLocation?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private void ApplySorting()
    {
        FilteredApps.SortDescriptions.Clear();
        switch (SelectedSort)
        {
            case var value when value == Loc["SortNameDesc"]:
                FilteredApps.SortDescriptions.Add(new SortDescription(nameof(AppItemViewModel.DisplayName), ListSortDirection.Descending));
                break;
            case var value when value == Loc["SortSizeDesc"]:
                FilteredApps.SortDescriptions.Add(new SortDescription(nameof(AppItemViewModel.SizeBytes), ListSortDirection.Descending));
                break;
            case var value when value == Loc["SortDateDesc"]:
                FilteredApps.SortDescriptions.Add(new SortDescription(nameof(AppItemViewModel.InstallDate), ListSortDirection.Descending));
                break;
            case "Nome ↑":
            default:
                FilteredApps.SortDescriptions.Add(new SortDescription(nameof(AppItemViewModel.DisplayName), ListSortDirection.Ascending));
                break;
        }
    }

    public async Task LoadAppsAsync()
    {
        await _loadGate.WaitAsync();
        try
        {
            IsUpdateMode = false;
            if (SelectedCategory == "Atualizações") SelectedCategory = "Todos";
            IsBusy = true;
            IsScanning = true;
            ShowProgress = true;
            ProgressMax = 3;
            ProgressCurrent = 0;
            RegistryEngineStatus = "Aguardando";
            StoreEngineStatus = "Aguardando";
            ExtensionEngineStatus = "Aguardando";
            StatusText = Loc["StatusScanning"];

            var progress = new Progress<CompositeAppScanner.ScanProgress>(update =>
            {
                if (update.Engine == "Registro") RegistryEngineStatus = update.Status;
                if (update.Engine == "Apps da Loja") StoreEngineStatus = update.Status;
                if (update.Engine == "Extensões") ExtensionEngineStatus = update.Status;
                ProgressCurrent = update.Completed;
                StatusText = $"{update.Engine}: {update.Status.ToLowerInvariant()}...";
            });

            var scanned = await _scanner.ScanAsync(default, progress);
            _cachedInstalledApps = scanned.ToList();
            IsScanning = false;

            // A lista anterior permanece visível durante a varredura. Só a
            // substituímos quando os motores terminaram, evitando uma tela
            // vazia se o usuário clicar em Atualizar enquanto carrega.
            Apps.Clear();
            foreach (var app in scanned)
            {
                Apps.Add(new AppItemViewModel(app, UpdateSelectionStats));
            }

            TotalAppsCount = Apps.Count;
            StatusText = $"{TotalAppsCount} {Loc["AppsFound"]}";
        }
        catch (Exception ex)
        {
            StatusText = $"Erro: {ex.Message}";
            IsScanning = false;
        }
        finally
        {
            ShowProgress = false;
            IsBusy = false;
            OnPropertyChanged(nameof(VisibleAppsCountText));
            UpdateSelectionStats();
            _loadGate.Release();
        }
    }

    private void UpdateSelectionStats()
    {
        var selected = Apps.Where(a => a.IsSelected).ToList();
        SelectedAppsCount = selected.Count;

        var totalBytes = selected.Sum(a => a.SizeBytes);
        SelectedSizeText = FormatBytes(totalBytes);
        OnPropertyChanged(nameof(VisibleAppsCountText));
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        const double KB = 1024.0;
        const double MB = KB * 1024.0;
        const double GB = MB * 1024.0;

        if (bytes >= GB) return $"{bytes / GB:F1} GB";
        if (bytes >= MB) return $"{bytes / MB:F0} MB";
        if (bytes >= KB) return $"{bytes / KB:F0} KB";
        return $"{bytes} B";
    }

    private async Task UninstallSingleAsync(object? parameter)
    {
        if (parameter is not AppItemViewModel item) return;

        var confirmationMessage = item.Model.IsBrowserExtension
            ? $"Deseja remover permanentemente a extensão '{item.DisplayName}'?\n\nO navegador será fechado para excluir os arquivos, limpar o cache e impedir a reinstalação automática."
            : $"Deseja desinstalar '{item.DisplayName}'?";
        var confirm = AppDialog.Confirm(
            "Confirmar Desinstalação",
            confirmationMessage,
            "Desinstalar",
            "Cancelar");

        if (!confirm) return;

        IsBusy = true;
        StatusText = $"Desinstalando {item.DisplayName}...";

        var result = await _uninstaller.UninstallAsync(item.Model, quiet: false);
        IsBusy = false;

        if (result.Success)
        {
            StatusText = $"{item.DisplayName} desinstalado com sucesso!";

            if (item.Model.IsBrowserExtension)
            {
                AppDialog.Info(
                    "Extensão removida com sucesso",
                    $"'{item.DisplayName}' foi removida permanentemente.\n\n" +
                    "O navegador foi finalizado em segundo plano, os dados e preferências foram limpos e a proteção contra reinstalação automática foi ativada.");

                var checkExtLeftovers = AppDialog.Confirm(
                    "Limpeza de Resíduos",
                    $"Deseja verificar se sobraram pastas ou dados residuais desta extensão?",
                    "Verificar",
                    "Agora não");

                if (checkExtLeftovers)
                {
                    await ScanLeftoversForAppsAsync(new[] { item.Model });
                }

                await LoadAppsAsync();
                return;
            }

            var checkLeftovers = AppDialog.Confirm(
                "Limpeza de Resíduos",
                $"'{item.DisplayName}' foi desinstalado.\n\nDeseja verificar se sobraram pastas ou chaves de registro residuais?",
                "Verificar",
                "Agora não");

            if (checkLeftovers)
            {
                await ScanLeftoversForAppsAsync(new[] { item.Model });
            }

            await LoadAppsAsync();
        }
        else if (result.WasCancelledByUser)
        {
            StatusText = "Desinstalação cancelada pelo usuário.";
        }
        else if (result.IsMissingExecutable)
        {
            var cleanOrphan = AppDialog.Confirm(
                Loc["DialogOrphanTitle"],
                Loc["DialogOrphanMsg"],
                "Remover",
                "Manter",
                DialogKind.Warning);

            if (cleanOrphan)
            {
                LeftoverScanner.DeleteUninstallEntry(item.Model);
                StatusText = $"Entrada órfã de '{item.DisplayName}' removida.";
                await ScanLeftoversForAppsAsync(new[] { item.Model });
                await LoadAppsAsync();
            }
            else
            {
                StatusText = "Operação cancelada.";
            }
        }
        else if (result.RequiresForcedCleanup)
        {
            var forceRemove = AppDialog.Confirm(
                "Remoção Forçada",
                $"O desinstalador de '{item.DisplayName}' falhou ou não concluiu a remoção.\n\n" +
                $"Detalhes: {result.ErrorMessage}\n\n" +
                "Deseja executar a Remoção Forçada (encerrar processos, remover a entrada do Registro e buscar todos os arquivos e chaves residuais)?",
                "Forçar Remoção",
                "Cancelar",
                DialogKind.Warning);

            if (forceRemove)
            {
                UninstallationService.TerminateLockingAppProcesses(item.Model);
                LeftoverScanner.DeleteUninstallEntry(item.Model);
                StatusText = $"Remoção forçada aplicada a '{item.DisplayName}'. Varrendo resíduos...";
                await ScanLeftoversForAppsAsync(new[] { item.Model });
                await LoadAppsAsync();
            }
            else
            {
                StatusText = "Falha na desinstalação.";
            }
        }
        else
        {
            AppDialog.Error("Erro", $"Falha ao desinstalar: {result.ErrorMessage}");
            StatusText = "Falha na desinstalação.";
        }
    }

    private async Task UpdateAppsAsync()
    {
        if (IsBusy) return;

        IsUpdateMode = true;
        SelectedCategory = "Atualizações";
        IsBusy = true;
        StatusText = "Buscando atualizações de aplicativos...";

        try
        {
            // Se ainda não temos os aplicativos instalados em cache, utiliza os itens atuais se existirem
            if (_cachedInstalledApps.Count == 0 && Apps.Count > 0)
            {
                _cachedInstalledApps = Apps.Select(a => a.Model).ToList();
            }

            var updates = await _updateScanner.ScanUpdatesAsync(_cachedInstalledApps);

            Apps.Clear();
            foreach (var app in updates)
            {
                Apps.Add(new AppItemViewModel(app, UpdateSelectionStats));
            }

            TotalAppsCount = Apps.Count;
            StatusText = Apps.Count == 0
                ? "Nenhuma atualização pendente. Todos os aplicativos estão em dia!"
                : $"{Apps.Count} aplicativo(s) com atualização disponível.";
        }
        catch (FileNotFoundException ex)
        {
            StatusText = "Provedor WinGet não disponível.";
            AppDialog.Info("Atualizar Aplicativos", ex.Message);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("winget", StringComparison.OrdinalIgnoreCase) ||
                                                    ex.Message.Contains("sessão de logon", StringComparison.OrdinalIgnoreCase))
        {
            StatusText = "WinGet indisponível neste perfil do Windows.";
            AppDialog.Info(
                "Atualizar Aplicativos",
                "O Windows não conseguiu iniciar o WinGet neste perfil. Repare ou reinstale o aplicativo 'Instalador de Aplicativo' pela Microsoft Store e tente novamente.\n\n" +
                ex.Message);
        }
        catch (Exception ex)
        {
            StatusText = "Falha ao consultar atualizações.";
            AppDialog.Error("Atualizar Aplicativos", $"Erro ao verificar atualizações de programas:\n\n{ex.Message}");
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(VisibleAppsCountText));
            UpdateSelectionStats();
        }
    }

    private async Task UpdateSelectedAppsAsync()
    {
        var selected = Apps.Where(a => a.IsSelected && !string.IsNullOrWhiteSpace(a.Model.WingetId)).ToList();
        if (selected.Count == 0) return;

        var confirm = AppDialog.Confirm(
            "Atualizar Aplicativos",
            $"Deseja iniciar a atualização de {selected.Count} aplicativo(s) selecionado(s)?",
            "Atualizar",
            "Cancelar");

        if (!confirm) return;

        IsBusy = true;
        ShowProgress = true;
        ProgressMax = selected.Count;
        ProgressCurrent = 0;
        var updated = 0;
        var failedList = new List<string>();

        try
        {
            var wingetPath = AppUpdateScanner.ResolveWingetPath();
            if (string.IsNullOrWhiteSpace(wingetPath))
            {
                throw new FileNotFoundException("O executável do WinGet não foi encontrado neste sistema.");
            }

            foreach (var item in selected)
            {
                ProgressCurrent++;
                StatusText = $"[{ProgressCurrent}/{selected.Count}] Atualizando {item.DisplayName}...";

                // 1. Tenta atualização silenciosa
                var result = await AppUpdateScanner.RunWingetAsync(
                    wingetPath,
                    new[] { "upgrade", "--id", item.Model.WingetId!, "--exact", "--silent",
                            "--accept-source-agreements", "--accept-package-agreements", "--disable-interactivity" });

                if (result.ExitCode == 0)
                {
                    updated++;
                }
                else
                {
                    // 2. Fallback interativo/sem silent se o instalador do pacote não aceitar modo silencioso
                    var fallbackResult = await AppUpdateScanner.RunWingetAsync(
                        wingetPath,
                        new[] { "upgrade", "--id", item.Model.WingetId!, "--exact",
                                "--accept-source-agreements", "--accept-package-agreements" });

                    if (fallbackResult.ExitCode == 0)
                    {
                        updated++;
                    }
                    else
                    {
                        failedList.Add(item.DisplayName);
                    }
                }
            }

            StatusText = failedList.Count == 0
                ? $"{updated} de {selected.Count} aplicativo(s) atualizado(s) com sucesso."
                : $"{updated} atualizado(s), {failedList.Count} falhou: {string.Join(", ", failedList)}";
        }
        catch (Exception ex)
        {
            StatusText = "Falha ao atualizar aplicativos.";
            AppDialog.Error("Atualizar aplicativos", ex.Message);
        }
        finally
        {
            ShowProgress = false;
            IsBusy = false;
        }

        await UpdateAppsAsync();
    }

    private async Task BatchUninstallAsync(bool quiet)
    {
        var selected = Apps.Where(a => a.IsSelected).ToList();
        if (selected.Count == 0) return;

        var mode = quiet ? "silenciosa (sem telas interativas)" : "padrão";
        var confirm = AppDialog.Confirm(
            "Confirmar Desinstalação em Lote",
            $"Deseja desinstalar {selected.Count} aplicativo(s) em modo {mode}?",
            "Desinstalar",
            "Cancelar");

        if (!confirm) return;

        IsBusy = true;
        ShowProgress = true;
        ProgressMax = selected.Count;
        ProgressCurrent = 0;

        var uninstalledSuccessfully = new List<AppItemViewModel>();
        var orphanedApps = new List<AppItemViewModel>();
        var failedApps = new List<(AppItemViewModel Item, UninstallResult Result)>();

        for (int i = 0; i < selected.Count; i++)
        {
            var appItem = selected[i];
            ProgressCurrent = i + 1;
            StatusText = $"[{i + 1}/{selected.Count}] Desinstalando: {appItem.DisplayName}...";

            var result = await _uninstaller.UninstallAsync(appItem.Model, quiet);
            if (result.Success)
            {
                uninstalledSuccessfully.Add(appItem);
            }
            else if (result.IsMissingExecutable)
            {
                orphanedApps.Add(appItem);
            }
            else if (!result.WasCancelledByUser)
            {
                failedApps.Add((appItem, result));
            }
        }

        ShowProgress = false;
        IsBusy = false;

        // Se o modo silencioso falhou para alguns programas, oferece fallback automático para o modo padrão
        if (quiet && failedApps.Count > 0)
        {
            var names = string.Join("\n• ", failedApps.Select(f => f.Item.DisplayName));
            var retryStandard = AppDialog.Confirm(
                "Modo Silencioso Indisponível",
                $"{failedApps.Count} aplicativo(s) não puderam ser removidos no modo silencioso:\n\n• {names}\n\nDeseja tentar removê-los no modo padrão (interativo)?",
                "Tentar Padrão",
                "Pular",
                DialogKind.Warning);

            if (retryStandard)
            {
                IsBusy = true;
                ShowProgress = true;
                ProgressMax = failedApps.Count;
                ProgressCurrent = 0;

                var remainingFailed = new List<(AppItemViewModel Item, UninstallResult Result)>();
                foreach (var (appItem, _) in failedApps)
                {
                    ProgressCurrent++;
                    StatusText = $"[{ProgressCurrent}/{failedApps.Count}] Tentando modo padrão: {appItem.DisplayName}...";

                    var stdResult = await _uninstaller.UninstallAsync(appItem.Model, quiet: false);
                    if (stdResult.Success)
                    {
                        uninstalledSuccessfully.Add(appItem);
                    }
                    else if (stdResult.IsMissingExecutable)
                    {
                        orphanedApps.Add(appItem);
                    }
                    else if (!stdResult.WasCancelledByUser)
                    {
                        remainingFailed.Add((appItem, stdResult));
                    }
                }

                failedApps = remainingFailed;
                ShowProgress = false;
                IsBusy = false;
            }
        }

        if (orphanedApps.Count > 0)
        {
            var cleanOrphans = AppDialog.Confirm(
                Loc["DialogOrphanTitle"],
                $"{orphanedApps.Count} aplicativo(s) não possuem arquivos de desinstalação válidos no disco (entradas órfãs).\n\nDeseja remover essas entradas inválidas do Registro do Windows e verificar resíduos?",
                "Remover",
                "Manter",
                DialogKind.Warning);

            if (cleanOrphans)
            {
                foreach (var orphan in orphanedApps)
                {
                    LeftoverScanner.DeleteUninstallEntry(orphan.Model);
                }
                uninstalledSuccessfully.AddRange(orphanedApps);
            }
        }

        if (failedApps.Count > 0)
        {
            var failedNames = string.Join("\n• ", failedApps.Select(f => f.Item.DisplayName));
            var forceBatch = AppDialog.Confirm(
                "Remoção Forçada",
                $"{failedApps.Count} aplicativo(s) não foram removidos pelo desinstalador nativo:\n\n• {failedNames}\n\nDeseja executar a Remoção Forçada (remover as entradas do Registro e buscar os arquivos e chaves residuais)?",
                "Forçar Remoção",
                "Ignorar",
                DialogKind.Warning);

            if (forceBatch)
            {
                foreach (var (appItem, _) in failedApps)
                {
                    UninstallationService.TerminateLockingAppProcesses(appItem.Model);
                    LeftoverScanner.DeleteUninstallEntry(appItem.Model);
                    uninstalledSuccessfully.Add(appItem);
                }
            }
        }

        StatusText = $"Concluído: {uninstalledSuccessfully.Count} de {selected.Count} processado(s) com sucesso.";

        if (uninstalledSuccessfully.Count > 0)
        {
            var checkLeftovers = AppDialog.Confirm(
                "Limpeza de Resíduos",
                $"{uninstalledSuccessfully.Count} aplicativo(s) foram processados.\n\nDeseja realizar a varredura profunda de resíduos (arquivos, pastas e chaves órfãs)?",
                "Verificar",
                "Agora não");

            if (checkLeftovers)
            {
                await ScanLeftoversForAppsAsync(uninstalledSuccessfully.Select(a => a.Model));
            }
        }

        await LoadAppsAsync();
    }

    private async Task ScanSelectedLeftoversAsync()
    {
        var selected = Apps.Where(a => a.IsSelected).Select(a => a.Model).ToList();
        if (selected.Count == 0) return;

        await ScanLeftoversForAppsAsync(selected);
    }

    private async Task ScanLeftoversForAppsAsync(IEnumerable<InstalledApp> apps)
    {
        IsBusy = true;
        StatusText = "Varrendo sistema em busca de pastas e registros residuais...";

        var leftoverVm = new LeftoversViewModel();
        CurrentLeftoversVm = leftoverVm;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in apps)
        {
            var items = await _leftoverScanner.ScanLeftoversAsync(app);
            foreach (var item in items)
            {
                var dedupKey = $"{item.ItemType}|{item.RegistryKeyPath ?? item.Path}|{item.ValueName}|{item.RegistryView}";
                if (seen.Add(dedupKey))
                {
                    leftoverVm.Items.Add(item);
                }
            }
        }

        IsBusy = false;

        if (leftoverVm.Items.Count == 0)
        {
            StatusText = "Nenhum resíduo foi encontrado.";
            AppDialog.Info("Limpeza de Resíduos", "Nenhum resíduo órfão foi encontrado. O sistema está limpo!");
        }
        else
        {
            StatusText = $"{leftoverVm.Items.Count} itens residuais encontrados.";
            ShowLeftoversDialog = true;
        }
    }

    private void OpenInstallFolder(object? parameter)
    {
        if (parameter is AppItemViewModel item && !string.IsNullOrEmpty(item.InstallLocation) && Directory.Exists(item.InstallLocation))
        {
            try
            {
                Process.Start("explorer.exe", item.InstallLocation);
            }
            catch (Exception ex)
            {
                AppDialog.Warning("Aviso", $"Não foi possível abrir a pasta: {ex.Message}");
            }
        }
    }

    private void ApplyTheme(bool isDark)
    {
        if (Application.Current == null) return;

        var dictUri = isDark 
            ? "Resources/ThemeDark.xaml" 
            : "Resources/ThemeLight.xaml";

        var newDict = new ResourceDictionary { Source = new Uri(dictUri, UriKind.Relative) };
        var merged = Application.Current.Resources.MergedDictionaries;

        if (merged.Count > 0)
        {
            merged[0] = newDict;
        }
        else
        {
            merged.Add(newDict);
        }
    }
}
