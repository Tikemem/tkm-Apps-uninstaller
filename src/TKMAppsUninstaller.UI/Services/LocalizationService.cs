using System;
using System.Collections.Generic;
using System.Globalization;
using TKMAppsUninstaller.UI.ViewModels;

namespace TKMAppsUninstaller.UI.Services;

public class LanguageItem
{
    public required string Code { get; init; }
    public required string DisplayName { get; init; }
    public required string CountryFlag { get; init; }
}

public class LocalizationService : ObservableObject
{
    private static LocalizationService? _instance;
    public static LocalizationService Instance => _instance ??= new LocalizationService();

    private string _currentLanguageCode = "pt-BR";

    public IReadOnlyList<LanguageItem> AvailableLanguages { get; } = new List<LanguageItem>
    {
        new() { Code = "pt-BR", DisplayName = "Português", CountryFlag = "BR" },
        new() { Code = "en-US", DisplayName = "English", CountryFlag = "US" },
        new() { Code = "es-ES", DisplayName = "Español", CountryFlag = "ES" },
        new() { Code = "zh-CN", DisplayName = "中文 (简体)", CountryFlag = "CN" },
        new() { Code = "fr-FR", DisplayName = "Français", CountryFlag = "FR" },
        new() { Code = "de-DE", DisplayName = "Deutsch", CountryFlag = "DE" },
        new() { Code = "ja-JP", DisplayName = "日本語", CountryFlag = "JP" },
        new() { Code = "pt-PT", DisplayName = "Português", CountryFlag = "PT" }
    };

    private LanguageItem _selectedLanguage;
    public LanguageItem SelectedLanguage
    {
        get => _selectedLanguage;
        set
        {
            if (SetProperty(ref _selectedLanguage, value))
            {
                SetLanguage(value.Code);
            }
        }
    }

    private LocalizationService()
    {
        // Detect system culture
        var sysCode = CultureInfo.CurrentUICulture.Name;
        LanguageItem? matched = null;

        foreach (var lang in AvailableLanguages)
        {
            if (lang.Code.Equals(sysCode, StringComparison.OrdinalIgnoreCase))
            {
                matched = lang;
                break;
            }
        }

        if (matched == null)
        {
            var twoLetter = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();
            matched = twoLetter switch
            {
                "pt" => sysCode.Contains("PT", StringComparison.OrdinalIgnoreCase) ? AvailableLanguages[7] : AvailableLanguages[0],
                "en" => AvailableLanguages[1],
                "es" => AvailableLanguages[2],
                "zh" => AvailableLanguages[3],
                "fr" => AvailableLanguages[4],
                "de" => AvailableLanguages[5],
                "ja" => AvailableLanguages[6],
                _ => AvailableLanguages[0]
            };
        }

        _selectedLanguage = matched;
        _currentLanguageCode = matched.Code;
    }

    public void SetLanguage(string code)
    {
        _currentLanguageCode = code;
        OnPropertyChanged(string.Empty); // Refresh all properties
    }

    public string this[string key]
    {
        get => Get(key);
        set { } // Prevents WPF default TwoWay bindings on Run.Text or other controls from throwing
    }

    public string Get(string key)
    {
        if (Translations.TryGetValue(_currentLanguageCode, out var dict) && dict.TryGetValue(key, out var val))
            return val;

        // Fallback to pt-BR then en-US
        if (Translations["pt-BR"].TryGetValue(key, out var fallback))
            return fallback;

        return key;
    }

    private static readonly Dictionary<string, Dictionary<string, string>> Translations = new()
    {
        ["pt-BR"] = new()
        {
            ["AppTitle"] = "TKM Apps Uninstaller",
            ["TabUser"] = "Usuário",
            ["TabSystem"] = "Sistema",
            ["TabStore"] = "Apps da Loja",
            ["TabDesktop"] = "Apps Desktop",
            ["TabUpdates"] = "Atualizar aplicativos",
            ["TabExtensions"] = "Remover Extensão",
            ["AboutApp"] = "Sobre o aplicativo",
            ["AboutDescription"] = "Gerencie programas instalados, extensões de navegadores e atualizações disponíveis em um único lugar.\n\nVersão 1.0.1",
            ["SupportTooltip"] = "Apoie o projeto no Ko-fi",
            ["TabAll"] = "Todos",
            ["CategoryUserTitle"] = "Aplicativos do Usuário",
            ["CategorySystemTitle"] = "Componentes do Sistema",
            ["CategoryStoreTitle"] = "Aplicativos da Loja (UWP)",
            ["CategoryDesktopTitle"] = "Aplicativos Desktop (Win32)",
            ["CategoryAllTitle"] = "Todos os Aplicativos",
            ["CategoryProgramsTitle"] = "Programas instalados",
            ["CategoryExtensionTitle"] = "Extensões de navegadores",
            ["CategoryUpdatesTitle"] = "Atualizações disponíveis",
            ["SearchPlaceholder"] = "Pesquisar aplicativos...",
            ["SortNameAsc"] = "Nome ↑",
            ["SortNameDesc"] = "Nome ↓",
            ["SortSizeDesc"] = "Tamanho ↓",
            ["SortDateDesc"] = "Data ↓",
            ["ColVersion"] = "VERSÃO",
            ["ColDate"] = "DATA",
            ["ColSize"] = "TAMANHO",
            ["BtnQuietUninstall"] = "Desinstalação Silenciosa",
            ["BtnNormalUninstall"] = "Desinstalação Padrão",
            ["BtnLeftoverCleaner"] = "Limpeza de Resíduos",
            ["Selected"] = "selecionado(s)",
            ["AppsFound"] = "aplicativo(s) localizado(s).",
            ["CountApps"] = "aplicativo(s)",
            ["TipTheme"] = "Alternar Tema Claro / Escuro",
            ["TipRefresh"] = "Recarregar Lista de Aplicativos",
            ["TipUninstall"] = "Desinstalar este aplicativo",
            ["TipMore"] = "Mais Opções",
            ["MenuOpenFolder"] = "Abrir Local de Instalação",
            ["StatusReady"] = "Selecione aplicativos para desinstalar ou limpar resíduos.",
            ["StatusScanning"] = "Localizando aplicativos instalados e pacotes da loja...",
            ["DialogOrphanTitle"] = "Entrada Órfã Detectada",
            ["DialogOrphanMsg"] = "O desinstalador deste aplicativo não foi encontrado no disco.\n\nDeseja remover essa entrada inválida do Registro e buscar resíduos restantes?",
            ["Unknown"] = "Desconhecido",
            ["Close"] = "Fechar",
            ["DeleteSelectedLeftovers"] = "Excluir Selecionados",
            ["LeftoverTitle"] = "Limpador de Resíduos Órfãos",
            ["LeftoverDesc"] = "Selecione as pastas e chaves residuais encontradas para remoção limpa e segura."
        },
        ["en-US"] = new()
        {
            ["AppTitle"] = "TKM Apps Uninstaller",
            ["TabUser"] = "User",
            ["TabSystem"] = "System",
            ["TabStore"] = "Store Apps",
            ["TabDesktop"] = "Desktop Apps",
            ["TabUpdates"] = "Update apps",
            ["TabExtensions"] = "Remove Extension",
            ["AboutApp"] = "About the application",
            ["AboutDescription"] = "Manage installed programs, browser extensions, and available updates in one place.\n\nVersion 1.0.1",
            ["SupportTooltip"] = "Support the project on Ko-fi",
            ["TabAll"] = "All",
            ["CategoryUserTitle"] = "User Applications",
            ["CategorySystemTitle"] = "System Components",
            ["CategoryStoreTitle"] = "Store Applications (UWP)",
            ["CategoryDesktopTitle"] = "Desktop Applications (Win32)",
            ["CategoryAllTitle"] = "All Applications",
            ["CategoryProgramsTitle"] = "Installed programs",
            ["CategoryExtensionTitle"] = "Browser extensions",
            ["CategoryUpdatesTitle"] = "Available updates",
            ["SearchPlaceholder"] = "Search applications...",
            ["SortNameAsc"] = "Name ↑",
            ["SortNameDesc"] = "Name ↓",
            ["SortSizeDesc"] = "Size ↓",
            ["SortDateDesc"] = "Date ↓",
            ["ColVersion"] = "VERSION",
            ["ColDate"] = "DATE",
            ["ColSize"] = "SIZE",
            ["BtnQuietUninstall"] = "Silent Uninstall",
            ["BtnNormalUninstall"] = "Standard Uninstall",
            ["BtnLeftoverCleaner"] = "Clean Leftovers",
            ["Selected"] = "selected",
            ["AppsFound"] = "application(s) found.",
            ["CountApps"] = "app(s)",
            ["TipTheme"] = "Toggle Light / Dark Theme",
            ["TipRefresh"] = "Reload Application List",
            ["TipUninstall"] = "Uninstall this application",
            ["TipMore"] = "More Options",
            ["MenuOpenFolder"] = "Open Install Location",
            ["StatusReady"] = "Select applications to uninstall or clean leftovers.",
            ["StatusScanning"] = "Scanning installed applications and Store packages...",
            ["DialogOrphanTitle"] = "Orphan Entry Detected",
            ["DialogOrphanMsg"] = "The uninstaller for this app was not found on disk.\n\nWould you like to remove this invalid entry from the Registry and clean leftovers?",
            ["Unknown"] = "Unknown",
            ["Close"] = "Close",
            ["DeleteSelectedLeftovers"] = "Delete Selected",
            ["LeftoverTitle"] = "Orphaned Leftovers Cleaner",
            ["LeftoverDesc"] = "Select leftover folders and registry keys found for clean and safe removal."
        },
        ["es-ES"] = new()
        {
            ["AppTitle"] = "TKM Apps Uninstaller",
            ["TabUser"] = "Usuario",
            ["TabSystem"] = "Sistema",
            ["TabStore"] = "Apps de Tienda",
            ["TabDesktop"] = "Apps Escritorio",
            ["TabUpdates"] = "Actualizar aplicaciones",
            ["TabExtensions"] = "Eliminar extensión",
            ["AboutApp"] = "Sobre la aplicación",
            ["AboutDescription"] = "Administra programas instalados, extensiones del navegador y actualizaciones disponibles en un solo lugar.\n\nVersión 1.0.1",
            ["SupportTooltip"] = "Apoya el proyecto en Ko-fi",
            ["TabAll"] = "Todos",
            ["CategoryUserTitle"] = "Aplicaciones de Usuario",
            ["CategorySystemTitle"] = "Componentes del Sistema",
            ["CategoryStoreTitle"] = "Aplicaciones de la Tienda (UWP)",
            ["CategoryDesktopTitle"] = "Aplicaciones de Escritorio (Win32)",
            ["CategoryAllTitle"] = "Todas las Aplicaciones",
            ["CategoryProgramsTitle"] = "Aplicaciones instaladas",
            ["CategoryExtensionTitle"] = "Extensiones del navegador",
            ["CategoryUpdatesTitle"] = "Actualizaciones disponibles",
            ["SearchPlaceholder"] = "Buscar aplicaciones...",
            ["SortNameAsc"] = "Nombre ↑",
            ["SortNameDesc"] = "Nombre ↓",
            ["SortSizeDesc"] = "Tamaño ↓",
            ["SortDateDesc"] = "Fecha ↓",
            ["ColVersion"] = "VERSIÓN",
            ["ColDate"] = "FECHA",
            ["ColSize"] = "TAMAÑO",
            ["BtnQuietUninstall"] = "Desinstalación Silenciosa",
            ["BtnNormalUninstall"] = "Desinstalación Estándar",
            ["BtnLeftoverCleaner"] = "Limpieza de Residuos",
            ["Selected"] = "seleccionado(s)",
            ["AppsFound"] = "aplicación(es) encontrada(s).",
            ["CountApps"] = "aplicación(es)",
            ["TipTheme"] = "Alternar Tema Claro / Oscuro",
            ["TipRefresh"] = "Recargar Lista de Aplicaciones",
            ["TipUninstall"] = "Desinstalar esta aplicación",
            ["TipMore"] = "Más Opciones",
            ["MenuOpenFolder"] = "Abrir Ubicación de Instalación",
            ["StatusReady"] = "Seleccione aplicaciones para desinstalar o limpiar residuos.",
            ["StatusScanning"] = "Buscando aplicaciones instaladas...",
            ["DialogOrphanTitle"] = "Entrada Huérfana Detectada",
            ["DialogOrphanMsg"] = "No se encontró el desinstalador en el disco.\n\n¿Desea eliminar esta entrada inválida del Registro y limpiar los residuos?",
            ["Unknown"] = "Desconocido",
            ["Close"] = "Cerrar",
            ["DeleteSelectedLeftovers"] = "Eliminar Seleccionados",
            ["LeftoverTitle"] = "Limpiador de Residuos Huérfanos",
            ["LeftoverDesc"] = "Seleccione las carpetas y claves residuales para una eliminación limpia y segura."
        },
        ["zh-CN"] = new()
        {
            ["AppTitle"] = "TKM Apps Uninstaller",
            ["TabUser"] = "用户",
            ["TabSystem"] = "系统",
            ["TabStore"] = "应用商店",
            ["TabDesktop"] = "桌面应用",
            ["TabUpdates"] = "更新应用",
            ["TabExtensions"] = "移除扩展",
            ["AboutApp"] = "关于应用程序",
            ["AboutDescription"] = "在一个地方管理已安装的程序、浏览器扩展和可用更新。\n\n版本 1.0.1",
            ["SupportTooltip"] = "在 Ko-fi 上支持项目",
            ["TabAll"] = "全部",
            ["CategoryUserTitle"] = "用户应用程序",
            ["CategorySystemTitle"] = "系统组件",
            ["CategoryStoreTitle"] = "应用商店应用 (UWP)",
            ["CategoryDesktopTitle"] = "桌面应用程序 (Win32)",
            ["CategoryAllTitle"] = "所有应用程序",
            ["CategoryProgramsTitle"] = "已安装的程序",
            ["CategoryExtensionTitle"] = "浏览器扩展",
            ["CategoryUpdatesTitle"] = "可用更新",
            ["SearchPlaceholder"] = "搜索应用程序...",
            ["SortNameAsc"] = "名称 ↑",
            ["SortNameDesc"] = "名称 ↓",
            ["SortSizeDesc"] = "大小 ↓",
            ["SortDateDesc"] = "日期 ↓",
            ["ColVersion"] = "版本",
            ["ColDate"] = "日期",
            ["ColSize"] = "大小",
            ["BtnQuietUninstall"] = "静默卸载",
            ["BtnNormalUninstall"] = "标准卸载",
            ["BtnLeftoverCleaner"] = "残留清理",
            ["Selected"] = "已选",
            ["AppsFound"] = "个应用程序找到。",
            ["CountApps"] = "个应用程序",
            ["TipTheme"] = "切换浅色 / 深色主题",
            ["TipRefresh"] = "刷新应用程序列表",
            ["TipUninstall"] = "卸载此应用程序",
            ["TipMore"] = "更多选项",
            ["MenuOpenFolder"] = "打开安装位置",
            ["StatusReady"] = "选择要卸载或清理残留的应用程序。",
            ["StatusScanning"] = "正在扫描已安装的应用和应用商店程序...",
            ["DialogOrphanTitle"] = "检测到残留注册项",
            ["DialogOrphanMsg"] = "磁盘上找不到该卸载程序。\n\n是否从注册表中删除此无效项并清理残留文件？",
            ["Unknown"] = "未知",
            ["Close"] = "关闭",
            ["DeleteSelectedLeftovers"] = "删除所选",
            ["LeftoverTitle"] = "残留文件清理器",
            ["LeftoverDesc"] = "选择找到的残留文件夹和注册表项进行安全清理。"
        },
        ["fr-FR"] = new()
        {
            ["AppTitle"] = "TKM Apps Uninstaller",
            ["TabUser"] = "Utilisateur",
            ["TabSystem"] = "Système",
            ["TabStore"] = "Apps du Store",
            ["TabDesktop"] = "Apps Bureau",
            ["TabUpdates"] = "Mettre à jour les applications",
            ["TabExtensions"] = "Supprimer l’extension",
            ["AboutApp"] = "À propos de l’application",
            ["AboutDescription"] = "Gérez les programmes installés, les extensions de navigateur et les mises à jour disponibles en un seul endroit.\n\nVersion 1.0.1",
            ["SupportTooltip"] = "Soutenir le projet sur Ko-fi",
            ["TabAll"] = "Tous",
            ["CategoryUserTitle"] = "Applications Utilisateur",
            ["CategorySystemTitle"] = "Composants Système",
            ["CategoryStoreTitle"] = "Applications du Store (UWP)",
            ["CategoryDesktopTitle"] = "Applications Bureau (Win32)",
            ["CategoryAllTitle"] = "Toutes les Applications",
            ["CategoryProgramsTitle"] = "Applications installées",
            ["CategoryExtensionTitle"] = "Extensions de navigateur",
            ["CategoryUpdatesTitle"] = "Mises à jour disponibles",
            ["SearchPlaceholder"] = "Rechercher des applications...",
            ["SortNameAsc"] = "Nom ↑",
            ["SortNameDesc"] = "Nom ↓",
            ["SortSizeDesc"] = "Taille ↓",
            ["SortDateDesc"] = "Date ↓",
            ["ColVersion"] = "VERSION",
            ["ColDate"] = "DATE",
            ["ColSize"] = "TAILLE",
            ["BtnQuietUninstall"] = "Désinstallation Silencieuse",
            ["BtnNormalUninstall"] = "Désinstallation Standard",
            ["BtnLeftoverCleaner"] = "Nettoyage des Résidus",
            ["Selected"] = "sélectionné(s)",
            ["AppsFound"] = "application(s) trouvée(s).",
            ["CountApps"] = "application(s)",
            ["TipTheme"] = "Basculer Thème Clair / Sombre",
            ["TipRefresh"] = "Actualiser la liste",
            ["TipUninstall"] = "Désinstaller cette application",
            ["TipMore"] = "Plus d'options",
            ["MenuOpenFolder"] = "Ouvrir l'emplacement",
            ["StatusReady"] = "Sélectionnez des applications à désinstaller ou nettoyer.",
            ["StatusScanning"] = "Recherche des applications installées...",
            ["DialogOrphanTitle"] = "Entrée Orpheline Détectée",
            ["DialogOrphanMsg"] = "Le désinstallateur est introuvable sur le disque.\n\nVoulez-vous supprimer cette entrée invalide du Registre et nettoyer les résidus ?",
            ["Unknown"] = "Inconnu",
            ["Close"] = "Fermer",
            ["DeleteSelectedLeftovers"] = "Supprimer la Sélection",
            ["LeftoverTitle"] = "Nettoyeur de Résidus",
            ["LeftoverDesc"] = "Sélectionnez les dossiers et clés de registre résiduels pour une suppression propre."
        },
        ["de-DE"] = new()
        {
            ["AppTitle"] = "TKM Apps Uninstaller",
            ["TabUser"] = "Benutzer",
            ["TabSystem"] = "System",
            ["TabStore"] = "Store-Apps",
            ["TabDesktop"] = "Desktop-Apps",
            ["TabUpdates"] = "Apps aktualisieren",
            ["TabExtensions"] = "Erweiterung entfernen",
            ["AboutApp"] = "Über die Anwendung",
            ["AboutDescription"] = "Verwalten Sie installierte Programme, Browser-Erweiterungen und verfügbare Updates an einem Ort.\n\nVersion 1.0.1",
            ["SupportTooltip"] = "Unterstützen Sie das Projekt auf Ko-fi",
            ["TabAll"] = "Alle",
            ["CategoryUserTitle"] = "Benutzeranwendungen",
            ["CategorySystemTitle"] = "Systemkomponenten",
            ["CategoryStoreTitle"] = "Store-Anwendungen (UWP)",
            ["CategoryDesktopTitle"] = "Desktop-Anwendungen (Win32)",
            ["CategoryAllTitle"] = "Alle Anwendungen",
            ["CategoryProgramsTitle"] = "Installierte Programme",
            ["CategoryExtensionTitle"] = "Browser-Erweiterungen",
            ["CategoryUpdatesTitle"] = "Verfügbare Updates",
            ["SearchPlaceholder"] = "Anwendungen suchen...",
            ["SortNameAsc"] = "Name ↑",
            ["SortNameDesc"] = "Name ↓",
            ["SortSizeDesc"] = "Größe ↓",
            ["SortDateDesc"] = "Datum ↓",
            ["ColVersion"] = "VERSION",
            ["ColDate"] = "DATUM",
            ["ColSize"] = "GRÖSSE",
            ["BtnQuietUninstall"] = "Stille Deinstallation",
            ["BtnNormalUninstall"] = "Standard-Deinstallation",
            ["BtnLeftoverCleaner"] = "Reste bereinigen",
            ["Selected"] = "ausgewählt",
            ["AppsFound"] = "Anwendung(en) gefunden.",
            ["CountApps"] = "App(s)",
            ["TipTheme"] = "Hell / Dunkel umschalten",
            ["TipRefresh"] = "Liste neu laden",
            ["TipUninstall"] = "Diese Anwendung deinstallieren",
            ["TipMore"] = "Weitere Optionen",
            ["MenuOpenFolder"] = "Installationsort öffnen",
            ["StatusReady"] = "Wählen Sie Anwendungen zum Deinstallieren oder Bereinigen.",
            ["StatusScanning"] = "Installierte Anwendungen werden gesucht...",
            ["DialogOrphanTitle"] = "Verwaister Eintrag Erkannt",
            ["DialogOrphanMsg"] = "Das Deinstallationsprogramm wurde nicht gefunden.\n\nMöchten Sie diesen Eintrag aus der Registrierung entfernen und Reste bereinigen?",
            ["Unknown"] = "Unbekannt",
            ["Close"] = "Schließen",
            ["DeleteSelectedLeftovers"] = "Auswahl löschen",
            ["LeftoverTitle"] = "Reste-Bereinigung",
            ["LeftoverDesc"] = "Wählen Sie verbliebene Ordner und Registrierungsschlüssel zur sicheren Entfernung aus."
        },
        ["ja-JP"] = new()
        {
            ["AppTitle"] = "TKM Apps Uninstaller",
            ["TabUser"] = "ユーザー",
            ["TabSystem"] = "システム",
            ["TabStore"] = "ストアアプリ",
            ["TabDesktop"] = "デスクトップ",
            ["TabUpdates"] = "アプリを更新",
            ["TabExtensions"] = "拡張機能を削除",
            ["AboutApp"] = "アプリについて",
            ["AboutDescription"] = "インストール済みアプリ、ブラウザ拡張機能、利用可能な更新を一か所で管理します。\n\nバージョン 1.0.1",
            ["SupportTooltip"] = "Ko-fiでプロジェクトを支援",
            ["TabAll"] = "すべて",
            ["CategoryUserTitle"] = "ユーザーアプリケーション",
            ["CategorySystemTitle"] = "システムコンポーネント",
            ["CategoryStoreTitle"] = "ストアアプリ (UWP)",
            ["CategoryDesktopTitle"] = "デスクトップアプリ (Win32)",
            ["CategoryAllTitle"] = "すべてのアプリ",
            ["CategoryProgramsTitle"] = "インストール済みアプリ",
            ["CategoryExtensionTitle"] = "ブラウザ拡張機能",
            ["CategoryUpdatesTitle"] = "利用可能な更新",
            ["SearchPlaceholder"] = "アプリを検索...",
            ["SortNameAsc"] = "名前 ↑",
            ["SortNameDesc"] = "名前 ↓",
            ["SortSizeDesc"] = "サイズ ↓",
            ["SortDateDesc"] = "日付 ↓",
            ["ColVersion"] = "バージョン",
            ["ColDate"] = "日付",
            ["ColSize"] = "サイズ",
            ["BtnQuietUninstall"] = "サイレントアンインストール",
            ["BtnNormalUninstall"] = "通常アンインストール",
            ["BtnLeftoverCleaner"] = "残存データの削除",
            ["Selected"] = "選択済み",
            ["AppsFound"] = "件のアプリが見つかりました。",
            ["CountApps"] = "件のアプリ",
            ["TipTheme"] = "ライト/ダークテーマの切り替え",
            ["TipRefresh"] = "アプリ一覧を更新",
            ["TipUninstall"] = "このアプリをアンインストール",
            ["TipMore"] = "その他のオプション",
            ["MenuOpenFolder"] = "インストール場所を開く",
            ["StatusReady"] = "アンインストールまたはクリーンアップするアプリを選択してください。",
            ["StatusScanning"] = "インストールされているアプリをスキャン中...",
            ["DialogOrphanTitle"] = "孤立したエントリが検出されました",
            ["DialogOrphanMsg"] = "アンインストーラーが見つかりませんでした。\n\nこの無効なレジストリエントリを削除して残存データをクリーンアップしますか？",
            ["Unknown"] = "不明",
            ["Close"] = "閉じる",
            ["DeleteSelectedLeftovers"] = "選択項目を削除",
            ["LeftoverTitle"] = "残存データクリーナー",
            ["LeftoverDesc"] = "安全に削除するために検出された残存フォルダーとレジストリキーを選択してください。"
        },
        ["pt-PT"] = new()
        {
            ["AppTitle"] = "TKM Apps Uninstaller",
            ["TabUser"] = "Utilizador",
            ["TabSystem"] = "Sistema",
            ["TabStore"] = "Apps da Loja",
            ["TabDesktop"] = "Apps Desktop",
            ["TabUpdates"] = "Atualizar aplicações",
            ["TabExtensions"] = "Remover extensão",
            ["AboutApp"] = "Sobre a aplicação",
            ["AboutDescription"] = "Gira aplicações instaladas, extensões de navegador e atualizações disponíveis num só lugar.\n\nVersão 1.0.1",
            ["SupportTooltip"] = "Apoie o projeto no Ko-fi",
            ["TabAll"] = "Todos",
            ["CategoryUserTitle"] = "Aplicações do Utilizador",
            ["CategorySystemTitle"] = "Componentes do Sistema",
            ["CategoryStoreTitle"] = "Aplicações da Loja (UWP)",
            ["CategoryDesktopTitle"] = "Aplicações Desktop (Win32)",
            ["CategoryAllTitle"] = "Todas as Aplicações",
            ["CategoryProgramsTitle"] = "Aplicações instaladas",
            ["CategoryExtensionTitle"] = "Extensões de navegador",
            ["CategoryUpdatesTitle"] = "Atualizações disponíveis",
            ["SearchPlaceholder"] = "Pesquisar aplicações...",
            ["SortNameAsc"] = "Nome ↑",
            ["SortNameDesc"] = "Nome ↓",
            ["SortSizeDesc"] = "Tamanho ↓",
            ["SortDateDesc"] = "Data ↓",
            ["ColVersion"] = "VERSÃO",
            ["ColDate"] = "DATA",
            ["ColSize"] = "TAMANHO",
            ["BtnQuietUninstall"] = "Desinstalação Silenciosa",
            ["BtnNormalUninstall"] = "Desinstalação Padrão",
            ["BtnLeftoverCleaner"] = "Limpeza de Resíduos",
            ["Selected"] = "selecionado(s)",
            ["AppsFound"] = "aplicação(ões) localizada(s).",
            ["CountApps"] = "aplicação(ões)",
            ["TipTheme"] = "Alternar Tema Claro / Escuro",
            ["TipRefresh"] = "Recarregar Lista de Aplicações",
            ["TipUninstall"] = "Desinstalar esta aplicação",
            ["TipMore"] = "Mais Opções",
            ["MenuOpenFolder"] = "Abrir Localização da Instalação",
            ["StatusReady"] = "Selecione aplicações para desinstalar ou limpar resíduos.",
            ["StatusScanning"] = "A localizar aplicações instaladas...",
            ["DialogOrphanTitle"] = "Entrada Órfã Detetada",
            ["DialogOrphanMsg"] = "O desinstalador desta aplicação não foi encontrado no disco.\n\nDeseja remover esta entrada inválida do Registo e procurar resíduos restantes?",
            ["Unknown"] = "Desconhecido",
            ["Close"] = "Fechar",
            ["DeleteSelectedLeftovers"] = "Eliminar Selecionados",
            ["LeftoverTitle"] = "Limpeza de Resíduos Órfãos",
            ["LeftoverDesc"] = "Selecione as pastas e chaves residuais encontradas para uma remoção limpa e segura."
        }
    };
}
