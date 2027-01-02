# PS3Backup

Aplicativo para Windows em .NET 10 que copia saves, troféus, a personalização da XMB e arquivos do webMAN MOD por HTTP.

## Uso

Coloque `PS3Backup.exe` em uma pasta com permissão de escrita e abra o arquivo. O aplicativo fica na área de notificação do Windows, ao lado do relógio. Ao abrir, ele começa a monitorar as categorias configuradas. Cada ciclo faz uma primeira cópia e uma segunda conferência. Ao detectar uma mudança, o programa inicia a atualização do item no próprio ciclo. Para saves, aguarda três segundos e confere se a listagem continua estável antes de baixar. Para usar novamente após reiniciar o Windows, abra o executável.

Clique com o botão direito no ícone para consultar o resultado e o horário da próxima verificação, fazer backup agora, abrir a configuração ou o registro e sair. **Sair** cancela o trabalho em andamento e encerra o monitoramento.

O aplicativo mantém um único registro, `PS3Backup.log`, ao lado do executável. Quando a próxima mensagem atingir ou ultrapassar 100 MiB (104.857.600 bytes), o programa substitui o registro por um novo de mesmo nome e grava nele essa mensagem. A troca também ocorre se o arquivo já estiver cheio na abertura.

Depois de abrir o registro principal, o programa remove a cópia `PS3Backup.log.1` deixada por versões anteriores. Se ela estiver bloqueada, a gravação continua e o programa tenta removê-la na próxima abertura do registro. Se o registro principal ficar indisponível, o menu da bandeja indica a falha e o backup continua enquanto o destino aceitar gravações.

**Abrir pasta raiz dos backups** abre a pasta configurada em `PastaRaiz`, onde ficam `Save`, `Trophy`, `WebMan` e `XMB`.

## Monitoramento de alterações

O aplicativo detecta alterações consultando as pastas por HTTP. A detecção depende do tempo até a próxima leitura de cada pasta. Se o jogo salvar várias vezes entre duas leituras, só a versão que ainda estiver disponível poderá ser copiada.

Após terminar a segunda conferência, o programa dá um descanso ao webMAN antes de iniciar outro ciclo. A linha `[Monitoramento]` no registro informa a pausa prevista.

- **5 segundos** em condições normais. O tempo de percorrer as pastas se soma a essa pausa.
- **30 segundos** se uma listagem demorar pelo menos 500 ms ou houver nova tentativa de uma requisição.
- **5 minutos** se o PS3 não for encontrado, a conexão for interrompida ou o programa não conseguir iniciar o ciclo ou gravar o índice.

Durante a pausa, **Fazer backup agora** antecipa a próxima leitura. A proteção manual de um save pode adiar o início da verificação até terminar. Os ciclos não se sobrepõem. Só uma instância pode rodar por sessão do Windows.

## Como localizar o resultado de cada pasta

Escolha **Abrir registro** no menu da bandeja. O arquivo `PS3Backup.log` registra a data e a hora local de cada ação com milissegundos, na bandeja, em `--uma-vez` e nos comandos de organização local. As linhas de sucesso também recebem horário. Para ver o último ciclo, vá ao fim do arquivo e procure por `[INÍCIO]` ou pelo identificador da pasta, como `BCJS37016-GAME6`.

- `[Inicial]` identifica a primeira passagem e `[Conferência]` identifica a segunda. O registro mostra cada pasta e cada arquivo conferido, inclusive os inalterados. Uma listagem sem mudanças na segunda passagem confirma os metadados da pasta.
- `[RECEBIDO]` indica um componente do save ainda em validação. `[CÓPIA PRESERVADA]` mostra o jogo, o identificador, o perfil, os arquivos recebidos e reutilizados e o caminho da versão publicada. `[ROTAÇÃO]` indica a versão antiga removida.
- `[NOVA QUARENTENA]` informa os motivos e o destino da cópia suspeita. `[JÁ EM QUARENTENA]` indica uma cópia já conhecida. O relatório completo fica em `DIAGNOSTICO.txt` na pasta datada da quarentena.
- `[REJEITADA]` indica por que a atualização não entrou no histórico. Por exemplo, o jogo pode ter voltado a gravar durante o download. Esse evento, por si só, não comprova corrupção. `[FALHA]` e `[AVISO]` identificam outros problemas.
- `[DESTAQUES]` reúne as ocorrências importantes antes do resumo, com o horário original de cada evento. Uma versão pode ser preservada e outra atualização do mesmo save ser rejeitada minutos depois. Os dois resultados aparecem na ordem em que aconteceram. O resumo separa rejeições das demais falhas.

O monitoramento funciona sem enviar notificações automáticas do Windows. Consulte o resumo no menu da bandeja e os detalhes de cada ocorrência no registro.

## Histórico dos saves

**Ao atualizar**, selecione **Sair** na bandeja e substitua o executável. Mantenha o JSON atual. Na próxima verificação com o PS3 disponível, o programa agrupa os históricos existentes por jogo e converte as datas antigas. Para organizar somente os históricos locais, com o aplicativo fechado, execute `PS3Backup.exe --organizar-saves`. Esse modo funciona com o console desligado e usa a configuração ao lado do executável.

Na bandeja, clique em **Abrir pasta raiz dos backups** e entre em `Save`. O caminho é `Save\<nome do jogo>\<pasta original do save>\<data e hora>\`. Com vários perfis, o ID do perfil vem antes do jogo. Cada identificador tem um histórico independente de até três versões. Mantenha o arquivo de controle `.versoes.json` junto delas.

O nome do jogo vem do campo `TITLE` do `PARAM.SFO` local. O programa remove marcas registradas e caracteres incompatíveis com o Windows, agrupa saves com o mesmo código de jogo e usa o nome curto GTA IV. Quando falta um título legível, usa o código do jogo ou a pasta `Sem título (<identificador>)`. A pasta de cada save mantém o identificador original para restauração.

```text
Save\
  Gran Turismo 6\
    BCJS37016-GAME6\
      29_12_2026 - 15_11_50\
      29_12_2026 - 15_26_47\
    BCJS37016-BKUP6\
      29_12_2026 - 15_11_58\
  GTA IV\
    BLUS30127PROFILE\
      29_12_2026 - 15_13_03\
    BLUS30127SGTA412\
      29_12_2026 - 15_12_56\
```

As datas seguem `DD_MM_AAAA - HH_MM_SS` no horário local do computador. O Windows reserva os dois-pontos. Se duas versões tiverem o mesmo segundo, o aplicativo escolhe o próximo segundo livre. A rotação usa a ordem do histórico, inclusive na virada de mês ou ano. Se houver dois históricos com o mesmo identificador no perfil, o programa preserva ambos e registra o conflito.

Se o programa fechar durante a publicação de uma versão, a próxima leitura do histórico confere se a pasta completa chegou ao destino. Uma tentativa interrompida antes da transferência da pasta não entra na rotação. Se o controle for alterado durante uma cópia ou uma proteção manual, o programa interrompe a operação desse save e preserva o histórico encontrado.

Troféus, XMB e webMAN mantêm uma única versão incremental por arquivo.

## Proteção manual de um save saudável

1. Confirme que o jogo carrega a versão que deseja guardar.
2. Clique com o botão direito no ícone e escolha **Proteger save saudável…**. Se houver uma verificação em andamento, o seletor abrirá assim que ela terminar. Abra o jogo, entre na pasta do save e selecione uma das datas.
3. Confira o caminho antes de confirmar. O programa faz uma cópia local independente em `Save\<jogo>\<save>\Protegido\<data>\`. Com vários perfis, o ID vem antes do jogo.

Cada save pode ter uma cópia protegida além das três versões automáticas. Só uma nova proteção manual confirmada pode substituir a anterior. A versão antiga permanece se a cópia ou a validação falhar. Para restaurar, use o conteúdo da pasta datada dentro de `Protegido` e siga o guia do save.

Antes de pedir a confirmação, o programa registra o tamanho, a data e o SHA-256 dos arquivos selecionados. Se a seleção mudar ou se o conteúdo copiado divergir, a proteção anterior permanece intacta. Essa conferência é local.

## Validação e quarentena

O programa usa quatro verificações antes de atualizar o histórico.

1. **Estrutura.** Confere o [cabeçalho e as tabelas do PARAM.SFO](https://github.com/RPCS3/rpcs3/blob/master/rpcs3/Loader/PSF.cpp), o tamanho e o cabeçalho do `PARAM.PFD` quando presente, a leitura de `ICON0.PNG` segundo o [formato PNG](https://www.w3.org/TR/png-3/) e padrões anormais de bytes zerados nos dados.
2. **Histórico.** Compara os componentes com até três versões locais. Uma queda de pelo menos 75% em um arquivo de dados cuja referência tenha pelo menos 1 KiB gera um alerta. A referência é o tamanho anterior ou a mediana quando há três amostras.
3. **Estabilidade.** Quando precisa baixar arquivos, espera três segundos e confere as listagens do jogo antes da transferência. Repete a conferência após o download, inclusive quando os bytes recebidos coincidem com os da versão anterior. Reúne a cópia completa em uma pasta temporária e confere novamente o conteúdo dos componentes reutilizados do disco. Os pedidos ao console são sequenciais.
4. **Destino.** Publica uma versão aprovada antes de remover a mais antiga. Se só a data mudou, mantém o histórico. Um download incompleto, um componente desaparecido, um arquivo que ficou vazio, uma listagem instável ou um `PARAM.SFO` inválido impedem a atualização. O programa registra a falha e tenta de novo no próximo ciclo.

Uma cópia completa com sinais suspeitos fica em `Save\<jogo>\<save>\Quarentena\<data>\Dados\`. Consulte o arquivo `DIAGNOSTICO.txt` ao lado de `Dados`. O registro identifica as quarentenas e rejeições por jogo e perfil. O modo `--uma-vez` retorna código 1 se houver falha ou cópia em quarentena.

O limite padrão é de três cópias suspeitas por save. Para mudar, defina `"LimiteQuarentena": 5` no JSON, por exemplo. São aceitos valores de 1 a 100. O limite é aplicado na entrada de uma nova cópia suspeita e nunca atinge o histórico normal ou a cópia protegida. Com metadados confiáveis, o programa reconhece a última quarentena sem repetir o download. Sem eles, confere os bytes e evita duplicar a mesma versão.

**Limites da validação.** O programa não autentica assinaturas nem interpreta os dados internos de cada jogo. Um alerta pode refletir uma mudança legítima, e um save aprovado ainda pode falhar no jogo. Guarde uma versão que você já testou.

## Organização dos troféus

O programa guarda uma cópia incremental em `Trophy\<jogo>\<NPWR>\`. Com vários perfis, o ID do perfil vem antes do jogo. O índice compartilhado `_TROPSYS_` fica na raiz de cada perfil e os arquivos de cada jogo ficam diretamente na pasta original, sem versões por data.

```text
Trophy\
  _TROPSYS_\
    TROPSYS.DAT
  GTA IV\
    NPWR00132_00\
      TROPUSR.DAT
  Gran Turismo 6\
    NPWR04712_00\
      TROPUSR.DAT
```

Na verificação completa, o programa lê o título nos arquivos locais `TROPCONF.SFM` ou `PARAM.SFO`. Se o nome ainda estiver indisponível, usa uma pasta provisória com o identificador. Repetições do mesmo NPWR no perfil são preservadas e registradas para conferência. Para organizar somente os troféus locais, com o aplicativo fechado, execute `PS3Backup.exe --organizar-trofeus`. Esse comando não acessa o console.

**Troca de perfil.** Em backups de perfil único, mantenha `Trophy\.perfil.json` no PC. Esse controle identifica o dono da coleção armazenada diretamente em `Trophy`. Ao atualizar uma instalação anterior, o programa procura o perfil no guia original e, se necessário, no índice. Se ambos estiverem ausentes, confira o perfil configurado antes da primeira execução. Um conflito identificado interrompe a categoria de troféus e preserva a coleção existente. Para usar outro perfil, escolha outra `PastaRaiz` ou configure os dois IDs em `Perfis`. Nesse caso, as cópias novas ficam em subpastas por perfil e a coleção anterior permanece no lugar.

**Restauração dos troféus.** Consulte `Trophy\COMO RESTAURAR.txt`. Monte uma cópia de trabalho com todas as pastas NPWR diretamente ao lado de `_TROPSYS_` do mesmo perfil. Os nomes dos jogos e os guias ficam apenas no PC.

## Personalização da XMB e recursos do webMAN

O ciclo completo da bandeja e o comando `--uma-vez` incluem estas pastas automaticamente, inclusive com um `appsettings.json` antigo. Não é preciso acrescentar os XMLs a `ArquivosWebMan`. Essa lista continua cuidando de arquivos avulsos, como `wm_config.bin`. Para desativar apenas as novas cópias, defina `"IncluirXmbEXmlhost": false`.

| Origem no PS3 | Destino dentro de `PastaRaiz` |
| --- | --- |
| `/dev_flash/vsh/resource/explore/xmb/` | `XMB\dev_flash-xmb\xmb\` |
| `/dev_hdd0/xmlhost/custom_menu.xml` | `XMB\dev_hdd0-xmlhost\custom_menu.xml` |
| `/dev_hdd0/xmlhost/` | `WebMan\dev_hdd0-xmlhost\xmlhost\` |

O programa percorre as duas árvores completas, inclusive `game_plugin` e suas subpastas, sem filtrar extensões. O menu personalizado já faz parte de `xmlhost`. O programa usa a cópia conferida no PC para manter a segunda via na XMB, sem outro download. Se essa segunda via faltar ou estiver danificada, o próximo ciclo pode recuperá-la localmente.

Cada uma das três pastas `dev_*` da tabela recebe um `COMO RESTAURAR.txt`. O programa só remove o antigo `path.txt` depois de conferir o guia gravado e confirmar que o marcador contém apenas o destino esperado. Anotações particulares e arquivos das árvores copiadas são preservados.

**Antes de atualizar o firmware ou reinstalar o sistema**, guarde uma cópia à parte da personalização que funciona. Uma nova leitura pode substituir os XMLs personalizados pelos que estiverem no PS3. Para restaurar o submenu personalizado, confira primeiro `game_plugin/mygames.xml` e `custom_menu.xml`. Depois consulte o guia da XMB para os arquivos de Jogo e Rede. A leitura usa `/dev_flash/`. O caminho `/dev_blind/vsh/resource/explore/xmb/` é exclusivo do guia de restauração manual. O aplicativo não habilita a escrita na flash.

## Guias de restauração

O PS3Backup gera arquivos `COMO RESTAURAR.txt` em português. Para encontrá-los, clique em **Abrir pasta raiz dos backups** e entre em `Save`. Cada jogo tem um guia de navegação. Dentro da pasta do save, o guia ao lado das datas indica o perfil, o nome original, o destino no PS3 e os procedimentos por pendrive ou rede com FileZilla Client e WinSCP. Com mais de um perfil, escolha primeiro a pasta do usuário.

Na verificação completa, o programa também atualiza os guias em `Trophy` e `WebMan`. O primeiro diferencia a sincronização pela PSN da recuperação local e relaciona os perfis. O segundo informa o destino de cada arquivo de configuração. Os guias usam o último endereço conhecido do console. Confirme a porta e as credenciais FTP no webMAN.

Encerre o PS3Backup antes de restaurar e guarde a cópia atual em outro local. Nunca transfira os guias, os arquivos de controle do programa ou a pasta de data para o PS3. A restauração é manual. O aplicativo continua acessando o console apenas para leitura por HTTP.

## Configuração e detecção do PS3

O aplicativo cria `appsettings.json` ao lado do executável quando o arquivo está ausente. Os padrões são `D:\Backups\PS3\` para o destino, `00000006` para o perfil e 30 segundos para o timeout. Edite o JSON pelo menu da bandeja. As alterações entram em vigor no próximo ciclo. Um JSON inválido é preservado para correção. Use propriedades únicas e um caminho absoluto para `PastaRaiz`. Cada rota em `ArquivosWebMan` precisa resultar em um nome de arquivo diferente no Windows.

A cada ciclo, o aplicativo testa o último endereço salvo, inicialmente `http://192.168.18.106`. Se estiver indisponível, procura o webMAN na rede IPv4 local, confirma a resposta e salva o IP encontrado no mesmo JSON. Se o PS3 estiver desligado, mantém os backups e tenta novamente no próximo horário.

Para uma execução avulsa pelo terminal, use `PS3Backup.exe --uma-vez` com a instância da bandeja encerrada. Durante o desenvolvimento, `dotnet run --project PS3Backup.csproj -- --uma-vez` usa o JSON ao lado do binário em `bin`. O `appsettings.json` do projeto é o modelo incorporado na compilação. Argumentos desconhecidos e tentativas de abrir uma segunda instância retornam o código 2.

## Backup incremental

O modo incremental é automático. Na primeira execução sem índice, o aplicativo baixa os arquivos e cria `.ps3backup.json` na raiz do destino. Mantenha esse arquivo junto de `Save`, `Trophy`, `WebMan` e `XMB`, inclusive ao mover o backup para outro disco.

Nas execuções seguintes, o aplicativo consulta as listagens do PS3 e compara a data e o tamanho em bytes de cada arquivo com o índice. Antes de pular um download, verifica também o SHA-256 da cópia local. Recupera arquivos ausentes ou danificados e baixa arquivos novos, alterados ou sem metadados confiáveis. O resumo contabiliza os bytes dos arquivos baixados, sem incluir as listagens HTML.

O webMAN pode mostrar datas apenas até o minuto. Se o horário exibido coincidir com o minuto da cópia no PC, em horário local ou UTC, o programa pode reler o arquivo na conferência final. Assim ele consegue distinguir duas gravações de tamanho igual nesse intervalo. Se o conteúdo do save continuar igual, o histórico mantém uma única versão.

O backup mantém os arquivos locais que deixaram de existir no console. Se houver falhas, execute novamente para retomar a partir das cópias concluídas. A substituição de um arquivo só ocorre após o download completo. Se dois itens da mesma listagem gerarem o mesmo nome no Windows, o programa registra o conflito e preserva os arquivos locais. O programa também recusa um `wm_config.bin` vazio.

O programa verifica se o índice foi criado ou alterado por outro processo durante a cópia. Se houver conflito, preserva a edição encontrada, registra a falha e recarrega o índice no próximo ciclo. Um índice com chaves duplicadas precisa ser reconstruído a partir dos arquivos do console.

## Mudanças durante o backup

Ao fim de cada ciclo, o programa faz uma rodada adicional de conferência das listagens. Confere as rotas configuradas do webMAN, os troféus, as pastas de personalização habilitadas e por último os saves de cada perfil. Cada jogo alterado é processado antes da leitura do próximo jogo. Se a pasta `savedata` ainda não existia no console, procura por ela mais uma vez.

O programa compara nomes, tamanhos e datas, inclusive nas subpastas. Saves novos ou alterados passam pela validação habitual ainda no mesmo ciclo. Antes de publicar uma versão, o programa confere os arquivos temporários com os dados recebidos e as cópias locais reutilizadas. Se um componente faltar, aparecer sem estar na listagem ou mudar durante a montagem, a tentativa é rejeitada. O histórico anterior fica intacto e o programa tenta de novo no próximo ciclo. Consulte as entradas `[Conferência]` em `PS3Backup.log`.

A conferência mantém os intervalos entre requisições e pode dobrar o número de listagens em um ciclo sem mudanças. Os arquivos com metadados confiáveis e inalterados continuam sem download. Cada pasta tem um instante de leitura diferente. Alterações posteriores à última leitura ficam para o próximo ciclo. Relógios dessincronizados, metadados ausentes ou mudanças que preservem tamanho e data podem impedir a detecção.

## Ritmo das consultas

Com um índice existente, o aplicativo continua conferindo todas as subpastas. A data de uma pasta pode permanecer igual quando o conteúdo de um arquivo muda. Cada listagem termina antes da próxima, e o cálculo dos hashes locais aproveita o intervalo entre consultas.

Em condições normais, o primeiro descanso dura 1,5 s. Após duas respostas seguidas de até 120 ms cada ou três de até 180 ms cada, o aplicativo pode iniciar uma listagem por segundo. Com três respostas seguidas de até 120 ms cada, o intervalo mínimo entre inícios passa para 750 ms. Nessa etapa, o descanso após cada resposta dura pelo menos 700 ms e pelo menos sete vezes a duração da resposta.

Com seis respostas consecutivas de até 100 ms, o intervalo mínimo entre inícios passa para 650 ms e o descanso mínimo para 600 ms. Com dez, os mínimos passam para 600 ms e 550 ms. Em todas as etapas abaixo de um segundo, o descanso também precisa durar pelo menos sete vezes o tempo da última resposta.

Após 12 respostas seguidas de até 180 ms, o programa usa a média das seis mais recentes para retomar o ritmo após pequenas oscilações. Nenhuma das seis pode ultrapassar 150 ms e no máximo duas podem passar de 120 ms.

- Pode voltar ao intervalo de 750 ms se a última resposta e a média forem de até 120 ms.
- Pode voltar ao intervalo de 600 ms se as seis respostas forem de até 120 ms e tanto a última quanto a média forem de até 100 ms.
- Se apenas uma das seis respostas passou de 120 ms, sem exceder 130 ms, o intervalo de 650 ms pode ser retomado após três respostas de até 100 ms, com média das seis de até 100 ms.

Após 12 respostas seguidas de até 120 ms, com as últimas três de até 100 ms e média das seis mais recentes de até 85 ms, o descanso pode cair para 525 ms. O programa mantém pelo menos 600 ms entre inícios e sete vezes a duração da última resposta como descanso nessa etapa. A conferência final usa as mesmas regras da primeira passagem. Todas as pastas continuam sendo verificadas.

Acima de 120 ms, o intervalo entre inícios volta a ser de pelo menos um segundo. Acima de 180 ms, a pausa volta a 1,5 s. Uma resposta de 500 ms ou mais durante o ciclo ou um erro transitório com o console conectado aumenta a pausa para 3 s pelo restante da execução. O primeiro download também encerra a aceleração.

Há uma exceção para a primeira tentativa de conexão no endereço configurado. Se a primeira listagem levar de 500 ms a menos de 1,5 s, o aplicativo mantém pausas de 3 s antes das próximas três listagens previstas. Só reinicia o ritmo gradual a partir de 1,5 s se as três levarem até 100 ms cada. Qualquer demora maior nessas três leituras, erro, download ou descoberta de outro endereço cancela a retomada. Uma primeira resposta de 1,5 s ou mais mantém a pausa de 3 s. Nenhuma consulta extra é feita.

Para acompanhar o desempenho, consulte as linhas `[Conferência]` e `[HTTP]` do registro. Elas mostram quantas listagens foram recebidas antes da conferência e no total, a duração média e máxima das respostas e a quantidade de novas tentativas. O resumo do ciclo inclui o tempo das pausas e do trabalho no PC.

Para diagnosticar oscilações, defina a variável de ambiente `PS3BACKUP_DETALHAR_HTTP=1` antes de iniciar o programa. Cada linha adicional mostra a duração da listagem e a pausa prevista antes da próxima. Parte dessa pausa pode ser usada pelo trabalho local. O diagnóstico fica desativado por padrão e não gera pedidos extras ao console.

O programa limita cada listagem HTML a 8 MiB e mantém as transferências em série. Depois de estabelecer conexão, se duas operações seguidas esgotarem as tentativas por queda de rede ou sobrecarga HTTP (429 ou 503), ele interrompe o ciclo. A próxima verificação usa o índice das cópias concluídas.

## Verificação do projeto

No Windows com o SDK do .NET 10, execute `dotnet build PS3Backup.slnx -c Release` e `dotnet test PS3Backup.slnx -c Release`. Os testes usam respostas HTTP simuladas e pastas temporárias. O fluxo de publicação no GitHub também executa os testes antes de gerar o executável.
