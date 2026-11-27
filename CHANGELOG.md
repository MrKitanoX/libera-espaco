# Changelog

## 1.0.0 — 2026-11-27

Primeira versão.

- Lista programas (64/32 bits, HKLM e HKCU) e apps da Microsoft Store com ícone, fabricante, versão, tamanho e data.
- Desinstala pelo desinstalador oficial (MSI, Inno Setup, NSIS, Squirrel, Store) com modo silencioso opcional.
- Varredura profunda de resquícios: pastas (Program Files, ProgramData, AppData, Documentos…), atalhos, registro
  (Software, Classes, App Paths, Run, caches do Explorer, COM, Firewall…), serviços, tarefas agendadas e PATH,
  com nível de confiança e motivo para cada item.
- Remoção à força para entradas quebradas e modo forçado (finaliza processos, toma posse, agenda no reboot).
- Backup `.reg` de cada chave antes de apagar, botão de ponto de restauração.
- Pesquisa no Google para o programa e para cada resquício.
- Painel **Liberar espaço**: temporários, caches de navegadores e aplicativos, miniaturas, relatórios de erro, logs,
  shaders, ferramentas de desenvolvimento, Windows Update, Minidump e Lixeira.
- Distribuição: instalador (Inno Setup), portable self-contained e portable lite (requer .NET 8 Desktop Runtime).
