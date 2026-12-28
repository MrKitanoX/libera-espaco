# LiberaEspaço

Desinstalador, limpador e otimizador para Windows 10/11. Desinstala programas e faz uma **varredura profunda de
resquícios** (pastas, AppData, atalhos, registro, serviços, tarefas agendadas e PATH), limpa temporários e caches,
mostra o que ocupa o disco, encontra arquivos duplicados e esquecidos, controla o que abre com o Windows, atualiza
programas pelo winget, mostra a saúde dos discos, testa a velocidade da internet e roda os reparos oficiais do Windows. Tudo que é removido fica com backup e pode ser restaurado.
Interface moderna com tema escuro ou claro, em português ou inglês, sem dependências externas (C# / WPF / .NET 8).

Criado por **[MrKitanoX](https://github.com/MrKitanoX)**.

## Ferramentas

| Página | O que faz |
|---|---|
| **Início** | Quanto dá para liberar agora, espaço de cada unidade com histórico dos últimos 90 dias, sugestões (disco quase cheio, disco com problema, inicialização carregada, backups grandes) e o total já liberado. |
| **Programas** | Lista programas (64/32 bits, HKLM e HKCU) e apps da Microsoft Store. Roda o desinstalador oficial (MSI, Inno Setup, NSIS, Squirrel, Store), com modo silencioso opcional, e depois varre os resquícios. "Remover à força" serve para entradas quebradas. Marque vários programas (ou todos os visíveis) para desinstalar em lote ou só varrer, e revise os resquícios de todos numa lista só. Pesquisa no Google para o programa e para cada resquício. |
| **Sobras antigas** | Procura pastas deixadas por programas já desinstalados em AppData, ProgramData e Program Files, e atalhos que apontam para programas que não existem mais. Uma pasta só é oferecida se nenhum programa instalado, jogo da Steam ou da Epic, processo, serviço, item de inicialização, driver ou componente oculto a usar, e se nada nela mudou dentro do prazo escolhido (6 meses por padrão). Pastas que parecem ter jogos salvos vêm desmarcadas. |
| **Liberar espaço** | Limpeza por categoria: temporários do usuário e do Windows, cache de navegadores e aplicativos, cache de Internet, miniaturas, relatórios de erro, logs, shaders da GPU, ferramentas de desenvolvimento e Lixeira. Privacidade (histórico, cookies e preenchimento automático) vem desmarcada. Componentes do Windows: cache do Windows Update, Otimização de Entrega, Windows.old, limpeza do WinSxS pelo DISM, pontos de restauração antigos e logs do sistema. Oferece fechar os navegadores abertos antes. |
| **Limpeza automática** | Agenda a limpeza escolhida (diária, semanal ou mensal) numa tarefa do Windows, que roda sem abrir a janela e executa assim que possível se o PC estava desligado no horário. |
| **Analisador de disco** | Mostra o que ocupa cada unidade ou pasta, com barras e mapa de blocos proporcional. Duplo clique entra na pasta; itens podem ir para a Lixeira. Pastas do Windows e do perfil são protegidas. |
| **Arquivos grandes** | Procura arquivos grandes e antigos (Downloads por padrão) com filtro de tamanho, idade e tipo (instaladores, compactados, ISO, vídeos…). |
| **Duplicados** | Compara o conteúdo por SHA-256 (tamanho, depois início e fim, depois o arquivo inteiro). Ignora hard links, arquivos só na nuvem e, por padrão, pastas de projetos (`.git`, `node_modules`, `bin`, `obj`…). Regras para escolher qual cópia manter; nunca apaga todas as cópias de um grupo. |
| **Fotos parecidas** | Compara a imagem, não o arquivo: acha a mesma foto em outro tamanho ou qualidade e fotos em sequência. Nada vem marcado, as removidas vão para a Lixeira e sempre sobra uma de cada grupo. |
| **Mover de disco** | Leva programas e jogos grandes para outro disco interno NTFS e deixa uma junção no endereço antigo. Os arquivos ficam em `Programas movidos`, na raiz do outro disco. Copia, confere byte a byte e só então apaga o original; dá para trazer de volta. Se o programa for desinstalado, a varredura de resquícios também encontra os arquivos movidos. Recusa pastas do Windows, da Microsoft Store e de serviços. |
| **Inicialização** | Programas do registro Run, pastas Inicializar, tarefas de logon e boot e serviços automáticos de terceiros. Desativar usa o mesmo mecanismo do Gerenciador de Tarefas e pode ser desfeito; excluir guarda backup. Aponta entradas para arquivos que não existem mais. |
| **Atualizações** | Lista e instala atualizações pelo winget (fonte oficial `winget`), em modo silencioso. |
| **Menu e extensões** | Oculta itens do menu do botão direito (verbos e extensões do shell) de forma reversível. Lista as extensões de Chrome, Edge, Brave, Opera, Vivaldi e Firefox com a loja de origem, permissões amplas e instalações repetidas, e abre a página de extensões do navegador no perfil certo. |
| **Drivers antigos** | Encontra versões substituídas de drivers que nenhum dispositivo usa, nem os desconectados. Cada driver é exportado e conferido antes de sair, e a remoção nunca é forçada. |
| **Meu computador** | Processador, memória, placa de vídeo, monitores, placa-mãe, BIOS e Windows, com uso de CPU, memória, placa de vídeo, disco e rede ao vivo, temperatura da placa de vídeo e os programas que mais usam cada um. A ficha pode ser copiada para pedir suporte. |
| **Saúde dos discos** | Estado, vida útil restante, temperatura, espaço usado, tempo ligado, total gravado e erros de cada NVMe, SSD e HD, quando o disco informa, com histórico do desgaste, conferência diária opcional e teste de velocidade de leitura e gravação. |
| **Internet** | Testa download, upload, ping e oscilação, diz para que a conexão serve e guarda os últimos 50 testes no PC. Também compara e troca o servidor DNS. |
| **Reparo do Windows** | Ferramentas oficiais com um clique: DISM e SFC, chkdsk, otimização de unidades, cache DNS, redefinição da rede, ícones e miniaturas, Explorador, fila de impressão e cache da Microsoft Store. |
| **Ícone perto do relógio** | Opcional, em Configurações: mostra o espaço livre e faz uma limpeza rápida das categorias recomendadas. Com ele ligado, fechar a janela só a esconde. |
| **Backups** | Todas as sessões de remoção com o que foi salvo: chaves e serviços em `.reg`, tarefas em `.xml`, arquivos na Lixeira. Restaura item por item, avisando quando a pasta do programa já não existe. |

## Segurança

- **Lixeira primeiro**: arquivos e pastas removidos vão para a Lixeira sempre que a unidade tem uma. Só itens grandes
  demais para a Lixeira ou em unidades sem Lixeira são apagados de vez, e isso fica registrado.
- **Backup antes de apagar**: chaves de registro, serviços e tarefas são exportados antes. Ao remover um único valor,
  o backup guarda só aquele valor.
- **Outros programas são intocáveis**: entradas de desinstalação de programas que continuam instalados, pastas que
  contêm a instalação de outro programa e tarefas ou serviços que apontam para outro programa nunca são oferecidos.
  Códigos de produto compartilhados entre vários programas do mesmo fabricante não contam como evidência.
- Itens de confiança baixa vêm desmarcados; pastas do sistema e raízes de perfil nunca são oferecidas.
- Botão para criar ponto de restauração antes de mexer no sistema.
- **Confirmação antes de toda ação**: cada aviso tem "Não mostrar este aviso novamente"; os avisos ocultados voltam em
  Configurações > Avisos de confirmação.
- **Nunca sugerir**: itens marcados assim (e tudo dentro deles) somem de todas as varreduras. A lista fica em
  Configurações > Exceções.

## O que a varredura de resquícios cobre

| Área | O que procura |
|---|---|
| Pastas | Program Files (x86/x64), ProgramData, AppData Local/Roaming/LocalLow, Programs, Packages (Store), VirtualStore, Temp, perfil do usuário, Documentos, raiz das unidades e pastas de fabricante que ficariam vazias |
| Atalhos | Área de trabalho, Menu Iniciar, Inicializar e barra de tarefas (por nome ou pelo alvo do `.lnk`) |
| Registro | `Software` (HKCU/HKLM/WOW6432Node), `Classes`, `Applications`, `App Paths`, `Uninstall`, produtos do Windows Installer, `Run`/`RunOnce`, StartupApproved, MuiCache, AppCompatFlags, SharedDLLs, regras do Firewall, registros COM (CLSID/TypeLib) que apontam para a pasta do programa |
| Serviços | Serviços e drivers cujo `ImagePath` está na pasta do programa |
| Tarefas | Tarefas agendadas que executam algo da pasta do programa |
| PATH | Entradas do PATH (usuário e sistema) que apontam para o programa |

Cada item recebe um nível de confiança (**Alta**, **Média**, **Baixa**) com o motivo exibido na lista.

## Download

Na página de releases do GitHub há três pacotes:

| Arquivo | O que é |
|---|---|
| `LiberaEspaco-Setup-<versão>.exe` | Instalador (Inno Setup). Instala por usuário sem pedir senha de administrador; pode instalar "para todos" no diálogo. Cria atalho no Menu Iniciar e entrada em Programas e Recursos. |
| `LiberaEspaco-<versão>-portable.zip` | Portable self-contained: extraia e abra. Não precisa do .NET instalado. Com o `portable.txt` ao lado do exe, logs, backups e configurações ficam em `.\data`. |
| `LiberaEspaco-<versão>-portable-lite.zip` | Portable de menos de 1 MB. Exige o [.NET 8 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/8.0). |

Confira o `SHA256SUMS.txt` da release. O Windows SmartScreen pode avisar na primeira execução por o executável não ser
assinado digitalmente: clique em "Mais informações" e depois em "Executar assim mesmo".

O app pede elevação (UAC) ao abrir, porque precisa de administrador para chaves em HKLM, serviços, componentes do
Windows e arquivos em Program Files.

## Compilar

Requer o SDK do .NET 8 e, para o instalador, o [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```powershell
dotnet build -c Release
```

Gerar todos os pacotes em `dist\` (publish self-contained + ReadyToRun, zip portable, zip lite, instalador e
`SHA256SUMS.txt`):

```powershell
.\build-release.ps1
```

Use `-SkipInstaller` para pular o Inno Setup. A versão vem do `<Version>` em `LiberaEspaco.csproj`.

Testes automatizados (xUnit; usam uma pasta de dados temporária e nunca tocam nas configurações reais):

```powershell
dotnet test tests/LiberaEspaco.Tests
```

No GitHub, `.github/workflows/ci.yml` compila e roda os testes a cada envio. `release.yml` roda ao enviar uma tag
`v<versão>` igual ao `<Version>` do projeto: testa, gera os pacotes com o `build-release.ps1` e cria uma release em
**rascunho** com as notas do CHANGELOG, para revisar antes de publicar. O manifesto do winget fica em
`winget\manifests\m\MrKitanoX\LiberaEspaco\<versão>` (atualize o `InstallerSha256` com o hash do instalador da release).

## Linha de comando

```powershell
LiberaEspaco.exe --page disco                                      # abre numa página (inicio, programas, sobras, drivers, limpeza, disco, grandes, duplicados, fotos, mover, sistema, saude, internet, inicializacao, atualizacoes, contexto, reparo, backups, configuracoes, sobre)
LiberaEspaco.exe --lang en --theme light                           # idioma (pt, en, system) e tema (dark, light, system) só nesta execução
LiberaEspaco.exe --no-update-check                                 # não consulta o GitHub ao abrir
LiberaEspaco.exe --auto-clean                                      # limpeza automática com as categorias salvas (usado pela tarefa agendada)
LiberaEspaco.exe --auto-clean --dry-run --out resultado.txt        # simula a limpeza automática
LiberaEspaco.exe --scan "Nome do programa" --out resultado.txt     # varredura de resquícios sem interface
LiberaEspaco.exe --scan-ui "Nome do programa"                      # abre já com a varredura
LiberaEspaco.exe --diag <módulo> [argumentos] --out resultado.txt  # diagnóstico: startup, disk, large, dupes, updates, contextmenu, extensions, cleanup-analyze, backups, update-check, exclusions, notify, drivers, system, diskhealth, diskbench, speedtest, repair, history, render
```

## Atalhos do teclado

| Tecla | Ação |
|---|---|
| `Ctrl+K` | Busca rápida de páginas |
| `F5` | Atualiza a página aberta |
| `Ctrl+,` | Abre as Configurações |

## Arquivos do app

- Log: `%LocalAppData%\LiberaEspaco\logs\`
- Backups: `%LocalAppData%\LiberaEspaco\backups\<data> <programa>\` com `manifest.json`, `.reg` e `.xml`
- Configurações (tema, idioma, avisos ocultados, exceções, agendamento, pastas dos duplicados, serviços desativados,
  estatísticas): `%LocalAppData%\LiberaEspaco\settings.json`

## Avisos

- A limpeza de caches e temporários apaga definitivamente (não passa pela Lixeira).
- Revise os itens de confiança **baixa** antes de marcá-los: são nomes parecidos ou pastas de fabricante.
- Limpar Windows.old impede voltar para a versão anterior do Windows. A limpeza do WinSxS pode levar vários minutos.
- O Windows só cria um ponto de restauração por 24 horas, por padrão.
- O app só se conecta sozinho para consultar a última release no GitHub ao abrir. Desligue em Configurações >
  Atualizações e notificações. As outras conexões só acontecem quando você pede: baixar o instalador novo, procurar
  atualizações pelo winget, comparar servidores DNS, diagnosticar a conexão e testar a internet, que usa servidores da Cloudflare (ou do LibreSpeed) e pode gastar centenas de MB.
- A Cloudflare limita testes seguidos da mesma rede. Se isso acontecer, o app usa um servidor do LibreSpeed no lugar e mostra qual foi.
- O teste de velocidade do disco grava um arquivo temporário de até 1 GB e o apaga no fim.

## Licença

GPL-2.0. Veja o arquivo [LICENSE](LICENSE). © 2026 MrKitanoX.
