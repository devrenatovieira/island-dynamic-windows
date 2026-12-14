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
| Controles: Wi-Fi (redes e senha na ilha), Bluetooth (pareados e parear novos), saída de áudio e microfone, volume, brilho, Não perturbe, modo escuro, modo de energia, ações rápidas, bloquear/suspender/sair/reiniciar/desligar | ✅ | ✅ |
| Notificações | ✅ | ⏳ |
| IA (Claude Code, Codex: sessões e limites) | ✅ | ⏳ |
| Timers | ✅ | ⏳ |
| Área de transferência | ✅ | ⏳ |
| Downloads (em andamento na ilha, aviso de concluído com Abrir e Mostrar na pasta) | ✅ | ✅ |
| Reuniões (microfone/câmera em uso, tempo de chamada, próxima reunião da agenda) | ✅ | ✅ |

### Limites do Windows

- **Conectar um fone Bluetooth já pareado**: o Windows não oferece uma API pública para isso. A ilha mostra o estado e abre a página de Bluetooth das Configurações.
- **Lista de redes Wi-Fi**: no Windows 11 24H2 e mais novos, a busca de redes exige a **Localização** ligada para apps da área de trabalho. A ilha avisa quando ela está desligada.
- **Brilho**: funciona na tela do notebook. A maioria dos monitores externos não aceita brilho por software, e nesse caso o controle não aparece.
- **Luz noturna**: não tem API pública, então fica de fora.
- **Downloads**: a ilha olha só a pasta Downloads (mesmo se você a mudou de lugar). O Windows não informa o tamanho total de um download, então a ilha mostra quanto já chegou e a velocidade, sem porcentagem. Downloads salvos em outra pasta, ou por apps que não usam arquivo temporário, não aparecem.
- **Microfone e câmera em uso**: a ilha lê o mesmo registro que o Windows usa em Configurações → Privacidade, então mostra o app que está com o microfone ou a câmera, sem consultar nada a cada segundo. Compartilhamento de tela não tem registro equivalente e fica de fora.
- **Próxima reunião**: vem da agenda do Windows (Calendário e Outlook sincronizados no PC). O Windows pode negar a agenda a um app de área de trabalho sem identidade de pacote; nesse caso a próxima reunião não aparece (o motivo vai para o log) e o indicador de microfone e câmera continua funcionando. O novo Outlook guarda a agenda na nuvem e pode não aparecer aqui.
- **Botões de energia**: Suspender, Sair da sessão, Reiniciar e Desligar só agem num **segundo clique** em até 4 s. Um clique perdido nunca encerra a sessão.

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
