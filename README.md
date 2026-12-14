# Ilha Dinâmica para Windows

A versão Windows da [Ilha Dinâmica para Linux](https://github.com/devrenatovieira/island-dynamic-linux): uma pílula preta no topo da tela que muda de forma com **física de mola**, mostra o que está acontecendo no computador e vira uma central de controle quando você clica.

> Em desenvolvimento. O port é feito em lotes; a tabela abaixo diz o que já existe.

## Estado do port

| Recurso | Linux | Windows |
|---|---|---|
| Pílula com mola, temas, esconder em tela cheia | ✅ | ✅ |
| Início (relógio, data, saudação, nota rápida) | ✅ | ✅ |
| Personalizar Ilha, ícone na bandeja, iniciar com o Windows | ✅ | ✅ |
| Música (qualquer player do controle de mídia do Windows: capa, cor da capa, progresso, aleatório, repetir, troca de player) | ✅ | ✅ |
| Controles (Wi-Fi, Bluetooth, volume, brilho, energia) | ✅ | ⏳ |
| Notificações | ✅ | ⏳ |
| IA (Claude Code, Codex: sessões e limites) | ✅ | ⏳ |
| Timers, área de transferência, downloads, reuniões | ✅ | ⏳ |

## Requisitos

- Windows 10 2004 (build 19041) ou mais novo, x64 ou ARM64
- [.NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) (runtime de desktop) para rodar; SDK para compilar

## Compilar e rodar

```powershell
dotnet build IslandDynamic.slnx -c Release
dotnet run --project src/Island.App -c Release
```

Um executável único:

```powershell
dotnet publish src/Island.App -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

O projeto também compila no Linux (`EnableWindowsTargeting`), o que serve para CI e para checar o código. Para rodar, é preciso o Windows.

## Estrutura

| Pasta | O que tem |
|---|---|
| `src/Island.Core` | Lógica sem dependência de plataforma: mola, atividades, toasts, configurações, traduções. Testada em qualquer SO. |
| `src/Island.App` | O app WPF: janela da ilha, abas, serviços do Windows (WinRT), bandeja, Personalizar. |
| `tests/Island.Core.Tests` | Testes xUnit do núcleo. |

```powershell
dotnet test tests/Island.Core.Tests
```

## Por que WPF

WPF compila em qualquer sistema e roda em todo Windows 10/11 sem instalar o Windows App SDK. As APIs nativas (sessões de mídia, energia, Wi-Fi, Bluetooth, notificações) vêm do WinRT pelo TFM `net10.0-windows10.0.19041.0`, então o acesso é o mesmo de um app WinUI.

## Licença

GPL-3.0-or-later, como a versão Linux. Veja `LICENSE`.
