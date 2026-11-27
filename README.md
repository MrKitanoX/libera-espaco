# LiberaEspaço

Desinstalador e limpador para Windows 10/11 com **varredura profunda de resquícios**: lista todos os programas
instalados (incluindo apps da Microsoft Store), executa o desinstalador oficial e depois procura o que ficou para trás
em pastas, arquivos, atalhos, registro, serviços, tarefas agendadas e na variável PATH. O botão **Liberar espaço**
limpa arquivos temporários e caches por categoria. Interface escura moderna, sem dependências externas
(C# / WPF / .NET 8).

## Recursos

- **Lista completa**: programas de 64 e 32 bits (HKLM e HKCU) e apps da Microsoft Store, com ícone, fabricante,
  versão, tamanho e data. Pesquisa instantânea, filtros (Todos / Programas / Store / Com problemas) e ordenação.
- **Desinstalar e varrer**: roda o desinstalador do fabricante (MSI, Inno Setup, NSIS, Squirrel, Store…), espera
  terminar e faz a varredura profunda automaticamente.
- **Modo silencioso**: tenta desinstalar sem janelas (`msiexec /qn`, Inno `/VERYSILENT`, NSIS `/S`).
- **Só varrer**: procura resquícios sem desinstalar (útil para programas já removidos).
- **Remover à força**: ignora o desinstalador (quebrado ou ausente), finaliza os processos do programa e apaga
  diretamente arquivos, pastas e registros.
- **Modo forçado na remoção**: finaliza processos que travam arquivos, toma posse de pastas/chaves protegidas
  (`takeown`/`icacls`/ACL do registro) e agenda para a próxima reinicialização o que não puder ser apagado agora.
- **Pesquisar fonte no Google**: para o programa (nome + fabricante, "o que é / é seguro remover") e para cada
  resquício encontrado.
- **Segurança**: chaves de registro são exportadas (`.reg`) antes de apagar; botão para criar ponto de
  restauração; itens de confiança baixa vêm desmarcados; pastas do sistema e raízes de perfil nunca são oferecidas.
- **Liberar espaço**: analisa e limpa, por categoria, temporários do usuário e do Windows, cache de navegadores
  (Chrome, Edge, Brave, Opera, Vivaldi, Firefox), cache de aplicativos (Discord, Spotify, Steam, Teams, Slack,
  WhatsApp, Telegram, Epic), cache de Internet do Windows, miniaturas e ícones, relatórios de erro e CrashDumps,
  logs antigos de instaladores, cache de shaders (GPU), caches de ferramentas de desenvolvimento (npm, pip, NuGet…),
  cache do Windows Update, Minidump e Lixeira. Arquivos em uso são pulados e contados; temporários criados na
  última hora são preservados. As categorias mais agressivas vêm desmarcadas.
- Atalhos: `F5` atualiza, `Ctrl+F` pesquisa, `Esc` fecha os resultados, duplo clique = só varrer.

## O que a varredura cobre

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
| `LiberaEspaco-<versão>-portable.zip` | Portable self-contained: extraia e abra. Não precisa do .NET instalado. Com o `portable.txt` ao lado do exe, logs e backups ficam em `.\data`. |
| `LiberaEspaco-<versão>-portable-lite.zip` | Portable de menos de 1 MB. Exige o [.NET 8 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/8.0). |

Confira o `SHA256SUMS.txt` da release. O Windows SmartScreen pode avisar na primeira execução por o executável não ser
assinado digitalmente: clique em "Mais informações" → "Executar assim mesmo".

## Compilar

Requer o SDK do .NET 8 e, para o instalador, o [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```powershell
dotnet build -c Release
```

Gerar todos os pacotes de distribuição em `dist\` (publish self-contained + ReadyToRun, zip portable, zip lite,
instalador e `SHA256SUMS.txt`):

```powershell
.uild-release.ps1
```

Use `-SkipInstaller` para pular o Inno Setup. A versão vem do `<Version>` em `LiberaEspaco.csproj`.

O app pede elevação (UAC) ao abrir, pois precisa de administrador para remover chaves em HKLM, serviços e
arquivos em Program Files.

## Linha de comando (diagnóstico)

```powershell
LiberaEspaco.exe --scan "Nome do programa" --out resultado.txt   # varredura sem interface
LiberaEspaco.exe --scan-ui "Nome do programa"                     # abre já com a varredura
LiberaEspaco.exe --select "Nome do programa"                      # abre com o programa selecionado
LiberaEspaco.exe --cleanup                                          # abre direto no painel Liberar espaço
LiberaEspaco.exe --clean-dir "C:\pasta" --out resultado.txt        # testa o motor de limpeza numa pasta isolada
```

## Logs e backups

- Log: `%LocalAppData%\LiberaEspaco\logs\`
- Backups `.reg` das chaves apagadas: `%LocalAppData%\LiberaEspaco\backups\<data> <programa>\`
  (duplo clique no `.reg` restaura a chave).

## Avisos

- Arquivos e pastas são excluídos **definitivamente** (não vão para a Lixeira).
- Revise os itens de confiança **baixa** antes de marcá-los: são nomes parecidos ou pastas de fabricante.
- O Windows só cria um ponto de restauração por 24 horas, por padrão.

## Licença

GPL-2.0. Veja o arquivo [LICENSE](LICENSE).
