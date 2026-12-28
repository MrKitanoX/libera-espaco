# Changelog

## 2.0.0 — 2026-12-27

### Páginas novas
- **Internet**: testa download, upload, ping e oscilação com servidores da Cloudflare, só quando você clica. Se ela recusar, usa um segundo servidor e mostra qual foi. Diz se a conexão serve para vídeo em 4K, chamadas e jogos, avisa quando o cabo ou o Wi-Fi limita a velocidade e guarda os últimos 50 testes no PC. O IP público não é guardado nem mostrado.
- **Diagnóstico da conexão** na página Internet: confere separadamente o roteador, a internet e o DNS e diz onde está o problema.
- **Trocar o DNS** na página Internet: Cloudflare, Google, Quad9, OpenDNS, AdGuard ou os endereços que você digitar, com comparação do tempo de resposta. O servidor é testado antes e, se os sites pararem de abrir, a configuração anterior volta sozinha. "Desfazer troca" volta ao DNS de antes.
- **Saúde dos discos**: estado, vida útil restante, temperatura, espaço usado, tempo ligado, total gravado e lido, erros e o que foi conferido em cada NVMe, SSD e HD, quando o disco informa. Avisa com o motivo em linguagem simples e orienta o backup. Guarda o histórico do desgaste e, se você ligar, confere os discos uma vez por dia e avisa só quando algo piora. Inclui um teste de velocidade de leitura e gravação que não usa o cache do Windows.
- **Meu computador**: processador, memória, placa de vídeo, monitores, placa-mãe, BIOS e Windows, com uso de CPU, memória, placa de vídeo, disco e rede ao vivo, gráfico do último minuto, temperatura da placa de vídeo e os programas que mais usam cada parte. "Copiar ficha" gera um texto para suporte sem nome do PC, do usuário ou número de série.
- **Fotos parecidas**: acha a mesma foto em tamanhos ou qualidades diferentes e fotos tiradas em sequência, lado a lado, com a de maior resolução indicada. Nada vem marcado: você compara e decide. As removidas vão para a Lixeira e sempre sobra uma de cada grupo.
- **Mover de disco**: leva programas e jogos grandes para outro disco interno, e eles continuam abrindo pelos mesmos atalhos. Cada arquivo é copiado e conferido antes de o original sair, e "Trazer de volta" desfaz. Ao desinstalar um programa movido, os arquivos do outro disco aparecem entre os resquícios. Se o PC desligar no meio, a mudança é terminada ou desfeita ao abrir a página de novo.
- **Drivers antigos**: encontra versões substituídas que nenhum dispositivo usa, nem os desconectados. Cada driver é copiado e conferido antes de sair e pode ser devolvido em Backups.
- **Reparo do Windows**: ferramentas oficiais com um clique (DISM e SFC, chkdsk, otimização de unidades, DNS, rede, ícones, Explorador, impressão, Microsoft Store), com andamento ao vivo e resultado em linguagem simples.

### Interface
- Visual renovado e mais limpo em todas as páginas, nos temas claro e escuro, com contraste melhor.
- **Início** redesenhado: quanto dá para liberar agora em destaque e gráfico do espaço livre de cada unidade. Avisa quando o disco deve encher, só quando a tendência é firme.
- Menu lateral reorganizado, que pode ser recolhido para só ícones.
- **Busca rápida** com Ctrl+K, F5 para atualizar a página e Ctrl+, para as Configurações.
- O app lembra tamanho e posição da janela. Abrir de novo traz a janela já aberta para a frente.
- **Ordenar** em todas as listas, por tamanho, nome, data e outros critérios de cada página, com um botão para inverter a ordem.
- **Medidores circulares** para as porcentagens: vida útil e temperatura dos discos, uso de cada unidade no Início, processador, memória, placa de vídeo, disco e rede ao vivo em Meu computador.
- Todas as páginas seguem o mesmo desenho: filtros agrupados, total sempre visível, uma ação principal e o resto em menus.
- Em avisos de ação perigosa, Enter cancela em vez de confirmar.

### Limpeza e arquivos
- Novas categorias de limpeza: logs de aplicativos (marcada), músicas em cache do Spotify, cache de mídia da Adobe e instaladores de driver da NVIDIA (desmarcadas). Mais caches de shaders e de desenvolvimento.
- Ao terminar, um **resumo da limpeza** mostra quanto cada categoria liberou e o espaço livre antes e depois.
- **Temporários** usados nas últimas 24 horas, ou com um programa rodando de dentro da pasta, ficam inteiros.
- **Ícone perto do relógio**, desligado por padrão: mostra o espaço livre e faz uma limpeza rápida das categorias recomendadas. Com ele ligado, fechar a janela só a esconde.
- A lista de programas instalados pode ser exportada em CSV ou texto.
- Cancelar uma limpeza para na hora e informa o que já foi liberado.

### Correções de segurança dos seus arquivos
- **Duplicados**: arquivos de 64 a 128 KB com começo igual e final diferente podiam aparecer como idênticos. Além disso, depois de uma primeira exclusão era possível apagar a última cópia. Agora a cópia que fica é conferida de novo antes de qualquer exclusão.
- **Liberar espaço**: preserva os logins da Steam e da Epic, alterações do Office ainda não enviadas ao OneDrive e, por padrão, as músicas baixadas do Spotify. Arquivos temporários recém-criados com data antiga não são mais apagados.
- **Sobras antigas**: pastas que não puderam ser lidas não aparecem mais como vazias.
- **Analisador de disco**: não deixa apagar `Users`, `AppData` nem pastas que contêm pastas do sistema.
- **Pontos de restauração**: mantém o mais recente de cada unidade, não só um no PC inteiro.
- "Só varrer" em um programa ainda instalado não marca mais nada sozinho.
- As ferramentas do Windows são sempre chamadas pelo caminho completo.

### Outras correções
- Fechar o app durante uma operação em andamento agora pede confirmação.
- Texto escuro nos botões coloridos do tema claro.
- O Início mostrava números antigos ao voltar de uma limpeza e travava esperando discos lentos.
- Reiniciar o Explorador pelo app não o deixa mais aberto como administrador.

## 1.4.0 — 2026-12-23

### Correções importantes
- Um programa só conta como desinstalado quando sai de verdade. Antes, um desinstalador que falhava (por exemplo, MSI com
  código 1603) ou em que o usuário desistia no meio era tratado como sucesso, e os arquivos do programa ainda instalado
  podiam ser oferecidos como resquícios. Vale para um programa só e para o lote.
- Cancelar a desinstalação em lote não perde mais a limpeza: o LiberaEspaço oferece varrer os programas que já tinham sido
  desinstalados. Cancelar durante a varredura mostra o que já foi encontrado.
- A remoção à força não finaliza mais processos quando a pasta registrada pelo programa é genérica demais (como
  `C:\Program Files`).

### Novidades
- **Marcar todos**: caixa no cabeçalho da lista que marca ou desmarca todos os programas visíveis na pesquisa e no filtro.
- **Só varrer em lote**: procura resquícios de todos os programas marcados sem desinstalar nenhum. Os itens vêm desmarcados.
- **Remover à força em lote**: no fim do lote, os programas sem desinstalador que funcione podem ser removidos à força de
  uma vez. O modo forçado vale só para eles.
- "Varrer novamente" também funciona nos resultados em lote.

## 1.3.0 — 2026-12-04

- Nova página **Início**: espaço livre de cada unidade, alertas com atalhos (disco quase cheio, o que dá para limpar, muitos programas na inicialização, limpeza automática desligada, backups grandes) e o quanto o LiberaEspaço já liberou.
- Nova página **Configurações**: tema, idioma, avisos de confirmação, exceções, verificação de novas versões, notificações e pasta de dados.
- **Versão em inglês**: o idioma segue o do Windows ou pode ser escolhido em Configurações. O instalador também ficou em inglês e português.
- **Tema claro**, além do escuro, ou seguindo o modo do Windows.
- **Confirmação antes de toda ação** (desinstalar, remover, limpar, mandar para a Lixeira, desativar, restaurar, apagar backups…), cada uma com a opção "Não mostrar este aviso novamente". Os avisos ocultados voltam com um clique em Configurações.
- **Nunca sugerir**: botão nos resquícios, nas sobras antigas, nos arquivos grandes e nos duplicados para ignorar um item (e tudo dentro dele) em todas as varreduras. A lista de exceções fica em Configurações, onde também dá para adicionar pastas.
- **Desinstalação em lote**: marque vários programas, desinstale um depois do outro e revise os resquícios de todos juntos, cada um identificado pelo programa de origem.
- **Aviso de nova versão**: ao abrir, consulta a última release no GitHub (sem enviar dados pessoais; dá para desligar). A versão instalada baixa o instalador, confere o SHA-256 e atualiza; a portable abre a página da release.
- **Notificação do Windows** quando a limpeza automática agendada termina (pode ser desligada).
- Página **Sobre** com versão, autoria (MrKitanoX), recursos, compromissos (sem anúncios nem telemetria), links do projeto e informações técnicas.
- O executável e o instalador passam a identificar MrKitanoX como autor e fabricante.
- Testes automatizados (xUnit) e GitHub Actions: compilação e testes a cada envio; ao criar uma tag `v*`, os pacotes são gerados e uma release em rascunho é criada.
- Manifesto do winget em `winget\manifests`.
- Correção: resquícios mandados para a Lixeira agora aparecem como concluídos na lista, como os removidos.

## 1.2.0 — 2026-12-01

- Nova página **Sobras antigas**: encontra pastas de programas já desinstalados (AppData, ProgramData e Program Files) que não são modificadas há meses, e atalhos quebrados na Área de trabalho, Menu Iniciar e Inicializar. Antes de oferecer uma pasta, confere programas instalados (inclusive componentes ocultos), jogos da Steam e da Epic, processos, serviços, itens de inicialização, drivers e o fabricante dos executáveis dentro dela; pastas criadas junto com a instalação de outro programa são ignoradas. Pastas com jogos salvos, de editoras de jogos e de LocalLow ficam com confiança baixa e desmarcadas. Tudo vai para a Lixeira e pode ser restaurado em Backups.

## 1.1.0 — 2026-11-30

### Correção importante
- A varredura de resquícios podia oferecer, com confiança alta, as entradas de desinstalação de **outros programas do
  mesmo fabricante** quando eles compartilham o mesmo código de produto. Foi o que aconteceu com os componentes da
  NVIDIA (driver de vídeo, NVIDIA App, PhysX…) ao desinstalar o NVIDIA Broadcast. Agora códigos compartilhados são
  descartados, entradas de outros programas instalados nunca são oferecidas, pastas, tarefas e serviços de outros
  programas são ignorados, e a remoção recusa apagar a entrada de um programa que continua instalado.
- A tomada de posse de pastas não depende mais do idioma do Windows (antes usava `takeown /D S`, que só funciona em
  português).

### Novidades
- Menu lateral com páginas: Programas, Liberar espaço, Analisador de disco, Arquivos grandes, Duplicados,
  Inicialização, Atualizações, Menu e extensões, Backups.
- **Inicialização**: ativar, desativar e excluir itens do registro Run, das pastas Inicializar, tarefas de logon e boot
  e serviços automáticos de terceiros.
- **Analisador de disco** com mapa de blocos.
- **Arquivos grandes e antigos** e **Duplicados** (SHA-256, ignora hard links, arquivos na nuvem e pastas de projetos).
- **Atualizações** pelo winget.
- **Menu de contexto** (ocultar itens de forma reversível) e **extensões de navegador** (loja de origem, permissões
  amplas, instalações repetidas).
- **Liberar espaço**: grupos de categorias, privacidade dos navegadores (histórico, cookies, formulários), componentes
  do Windows (Otimização de Entrega, Windows.old, WinSxS, pontos de restauração antigos, logs do sistema) e opção de
  fechar os navegadores antes de limpar.
- **Limpeza automática** agendada.
- **Backups**: página de restauração com manifesto por sessão. Arquivos e pastas removidos vão para a Lixeira; tarefas
  e serviços passam a ter backup; ao remover um único valor de registro, o backup guarda só aquele valor.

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
