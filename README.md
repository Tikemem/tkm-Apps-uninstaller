# TKM Apps Uninstaller

**Versão 1.0.1**

O **TKM Apps Uninstaller** é um aplicativo WPF para Windows, desenvolvido em C# com .NET 8, que permite localizar, filtrar, atualizar e remover programas instalados.

O projeto também identifica extensões de navegadores e permite removê-las individualmente, com confirmação do usuário.

## Recursos

### Novidades da versão 1.0.1

- Versão do aplicativo atualizada para 1.0.1.
- Versão exibida na janela **Sobre o aplicativo** alinhada em todos os idiomas disponíveis.

### Programas instalados

- Leitura de aplicativos Win32 registrados no Windows.
- Leitura de aplicativos da Microsoft Store/UWP/MSIX.
- Separação entre aplicativos do usuário, componentes do sistema e aplicativos da Loja.
- Detecção de instaladores MSI, Inno Setup, NSIS, InstallShield, Squirrel, Burn e AppX/MSIX quando as informações estão disponíveis.
- Desinstalação padrão ou silenciosa quando o instalador oferece suporte.
- Limpeza opcional de resíduos após a desinstalação.

### Extensões de navegadores

O botão **Remover Extensão** localiza extensões nos perfis do usuário dos seguintes navegadores:

- Google Chrome
- Microsoft Edge
- Brave
- Vivaldi
- Opera
- Opera GX
- Mozilla Firefox

A remoção de extensões Chromium limpa as entradas encontradas nos arquivos `Preferences` e `Secure Preferences` e exclui a pasta completa do ID da extensão, incluindo suas versões instaladas. Para evitar bloqueios, o navegador correspondente deve estar completamente fechado antes da confirmação.

A sincronização da conta do navegador ou uma política corporativa pode reinstalar uma extensão removida localmente. Nesse caso, a extensão precisa ser removida também dos outros dispositivos sincronizados ou a sincronização de extensões precisa ser desativada nas configurações da conta.

### Atualizações

- O botão **Atualizar aplicativos** mostra somente programas que possuem atualização disponível.
- A consulta utiliza o Windows Package Manager (`winget`).
- O aplicativo tenta localizar o WinGet pelo repositório de pacotes, pelo alias do usuário, pelo `PATH` e pela pasta protegida `WindowsApps`.
- A lista apresenta nome, identificador, versão atual e versão disponível quando o WinGet fornece esses dados.
- É possível selecionar programas e executar atualizações em lote.

### Filtros

Cada categoria possui um filtro independente:

- **Usuário:** programas Win32 do usuário.
- **Apps da Loja:** aplicativos Microsoft Store/UWP/MSIX.
- **Remover Extensão:** somente extensões de navegadores.
- **Atualizar aplicativos:** somente programas com atualização disponível.

A pesquisa pode filtrar por nome, editor ou local de instalação. A lista também oferece ordenação por nome, tamanho e data.

### Interface

- Tema claro e escuro.
- Inicialização na categoria **Usuário**.
- Interface WPF com estilo visual inspirado no Windows 11.
- Janela **Sobre o aplicativo**.
- Coração ao lado do botão Sobre, apontando para [Ko-fi](https://ko-fi.com/tikemem).
- Tradução dinâmica para oito idiomas:
  - Português do Brasil
  - English
  - Español
  - 中文（简体）
  - Français
  - Deutsch
  - 日本語
  - Português de Portugal

## Estrutura do projeto

```text
TKMAppsUninstaller/
├── TKMAppsUninstaller.sln
├── build.bat
├── run.bat
├── nuget.config
├── README.md
└── src/
    ├── TKMAppsUninstaller.Core/
    │   ├── Models/
    │   ├── Scanning/
    │   ├── Uninstallation/
    │   ├── Utils/
    │   └── TKMAppsUninstaller.Core.csproj
    └── TKMAppsUninstaller.UI/
        ├── Resources/
        ├── Services/
        ├── Utils/
        ├── ViewModels/
        ├── Views/
        ├── App.xaml
        ├── MainWindow.xaml
        ├── app.manifest
        └── TKMAppsUninstaller.UI.csproj
```

A pasta `bin` da UI pode conter a saída Release final. As pastas `obj` e as demais saídas intermediárias de compilação não fazem parte do código-fonte e podem ser recriadas pelo processo de build.

## Como executar

### Executável Release

Depois da compilação, o executável fica em:

```text
src\TKMAppsUninstaller.UI\bin\Release\net8.0-windows\TKMAppsUninstaller.exe
```

Também é possível executar o arquivo `run.bat` na raiz do projeto.

### Compilar com o script

No Prompt de Comando ou PowerShell:

```cmd
build.bat
```

### Compilar com o .NET CLI

```cmd
dotnet build TKMAppsUninstaller.sln -c Release
```

O projeto não depende do nome da conta do Windows nem de um caminho fixo de usuário. O scanner utiliza o perfil da sessão atual e funciona quando o programa é instalado em diferentes pastas, inclusive `Program Files`.

## Requisitos

- Windows 10 versão 1809 ou posterior, ou Windows 11.
- .NET 8 Desktop Runtime para executar o aplicativo framework-dependent.
- Windows App Installer/WinGet para consultar e instalar atualizações de programas.
- Permissão de leitura no perfil do usuário para localizar extensões.
- O navegador precisa estar fechado durante a remoção de uma extensão.

A remoção de programas e arquivos protegidos pode exigir permissões adicionais conforme o aplicativo instalado e as permissões da conta do Windows.

## Segurança e Microsoft Defender

O projeto não contém código de download de arquivos, persistência por `RunOnce`, ofuscação, carregamento dinâmico de assemblies ou execução de comandos codificados.

O aplicativo interage com Registro, WinGet, desinstaladores, perfis de navegadores e, em alguns fluxos do Windows, PowerShell. Essas operações podem gerar alertas heurísticos em builds locais não assinadas digitalmente.

## Licença

MIT License

Copyright (c) 2026 Tikemem

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
