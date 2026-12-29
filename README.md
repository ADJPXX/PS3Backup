# PS3Backup

Aplicativo para Windows em .NET 10 que copia saves, troféus e configurações do webMAN MOD por HTTP.

## Uso

Coloque `PS3Backup.exe` em uma pasta com permissão de escrita e abra o arquivo. O aplicativo fica na área de notificação do Windows, ao lado do relógio. Na abertura ele verifica todas as categorias. Depois verifica os saves a cada 5 minutos e os troféus e configurações a cada 10 minutos. Para usar novamente após reiniciar o Windows, abra o executável.

Clique com o botão direito no ícone para consultar o resultado e o horário do próximo backup, fazer backup agora, abrir a configuração ou o registro e sair. **Sair** cancela o trabalho em andamento e encerra o agendamento. O registro `PS3Backup.log` fica ao lado do executável. Quando atinge 2 MiB, o ciclo seguinte guarda o registro anterior em `PS3Backup.log.1`.

Os intervalos contam entre os inícios das verificações. Se uma cópia demorar, o programa pula os horários vencidos e evita sobreposições. **Fazer backup agora** verifica todas as categorias e reinicia a contagem. Só uma instância pode rodar por sessão do Windows.

## Histórico dos saves

**Ao atualizar**, selecione **Sair** na bandeja antes de abrir o novo executável. A primeira verificação bem-sucedida de cada jogo organiza o backup existente como a primeira versão. Ela preserva os dados locais e usa a data da pasta antiga. Use a versão nova do aplicativo para trabalhar com essa estrutura.

Clique em **Abrir pasta de saves** na bandeja. Dentro de `Save`, cada pasta de jogo mantém até três cópias completas. Com vários perfis, o ID do perfil vem antes do jogo. As datas das novas pastas indicam a hora local em que o computador concluiu a cópia. Mantenha o arquivo de controle `.versoes.json` junto delas.

Por exemplo, após quatro alterações detectadas às 15h, 15h05, 15h10 e 15h15, ficam estas três versões do mesmo jogo.

```text
Save\BLUS31493GAMEPROGRESSION\
  2026-12-29_15-05-00-000\
  2026-12-29_15-10-00-000\
  2026-12-29_15-15-00-000\
```

O aplicativo consulta as listagens HTTP enquanto está aberto. Se houver várias gravações entre duas consultas, só a última disponível poderá ser copiada. Cada pasta de save tem seu próprio histórico. Troféus e configurações continuam com a cópia incremental atual.

O programa prepara os arquivos alterados em uma pasta temporária. Se só a data mudou e os bytes são iguais, o histórico fica intacto. Ao atualizar um save existente, ele confere novamente as listagens do jogo que mudou, junta os arquivos inalterados da cópia local e só remove a versão mais antiga depois que a nova está pronta. Uma falha de transferência, uma listagem instável ou um arquivo antes preenchido que agora está vazio impede essa atualização. Se faltar um componente antigo ao montar a nova versão, o programa preserva as cópias anteriores e registra o problema.

**Recuperação.** Escolha a pasta anterior ao travamento e copie todo o conteúdo para um local separado, sem misturar arquivos de versões diferentes. Para guardar indefinidamente uma versão que o jogo conseguiu abrir, copie-a para fora da árvore de backup. A verificação de integridade da transferência não garante que o jogo carregue o save. Três gravações corrompidas diferentes podem substituir as três boas na rotação.

## Guias de restauração

O PS3Backup gera arquivos \`COMO RESTAURAR.txt\` em português. Abra **Abrir pasta de saves** na bandeja e entre na pasta do jogo. O guia fica ao lado das versões datadas e indica o perfil, o nome original da pasta, o destino no PS3 e os procedimentos por pendrive ou rede com FileZilla Client e WinSCP. Com mais de um perfil, escolha primeiro a pasta do usuário.

Na verificação completa, o programa também atualiza os guias em \`Trophy\` e \`WebMan\`. O primeiro diferencia a sincronização pela PSN da recuperação local e relaciona os perfis. O segundo informa o destino de cada arquivo de configuração. Os guias usam o último endereço conhecido do console. Confirme a porta e as credenciais FTP no webMAN.

Encerre o PS3Backup antes de restaurar e guarde a cópia atual em outro local. Nunca transfira os guias, os arquivos de controle do programa ou a pasta de data para o PS3. A restauração é manual. O aplicativo continua acessando o console apenas para leitura por HTTP.

## Configuração e detecção do PS3

O aplicativo cria `appsettings.json` ao lado do executável quando o arquivo está ausente. Os padrões são `D:\Backups\PS3\` para o destino, `00000006` para o perfil e 30 segundos para o timeout. Edite o JSON pelo menu da bandeja. As alterações entram em vigor no próximo ciclo. Um JSON inválido é preservado para correção.

A cada ciclo, o aplicativo testa o último endereço salvo, inicialmente `http://192.168.18.106`. Se estiver indisponível, procura o webMAN na rede IPv4 local, confirma a resposta e salva o IP encontrado no mesmo JSON. Se o PS3 estiver desligado, mantém os backups e tenta novamente no próximo horário.

Para uma execução avulsa pelo terminal, use `PS3Backup.exe --uma-vez` com a instância da bandeja encerrada. Durante o desenvolvimento, `dotnet run --project PS3Backup.csproj -- --uma-vez` usa o JSON ao lado do binário em `bin`. O `appsettings.json` do projeto é o modelo incorporado na compilação.

## Backup incremental

O modo incremental é automático. Na primeira execução sem índice, o aplicativo baixa os arquivos e cria `.ps3backup.json` na raiz do destino. Mantenha esse arquivo junto de `Save`, `Trophy` e `WebMan`, inclusive ao mover o backup para outro disco.

Nas execuções seguintes, o aplicativo consulta as listagens do PS3 e compara a data e o tamanho em bytes de cada arquivo com o índice. Antes de pular um download, verifica também o SHA-256 da cópia local. Recupera arquivos ausentes ou danificados e baixa arquivos novos, alterados ou sem metadados confiáveis. O resumo contabiliza os bytes dos arquivos baixados, sem incluir as listagens HTML.

O webMAN pode mostrar datas apenas até o minuto. Se a cópia começou no mesmo minuto que o console exibe, o aplicativo volta a ler esse arquivo na próxima execução. Essa proteção usa o relógio do computador em UTC. Relógios dessincronizados ou mudanças que preservem a data e o tamanho podem impedir a detecção. Para forçar uma nova cópia de um arquivo específico, mova sua cópia local para fora do destino e execute o aplicativo novamente.

O backup mantém os arquivos locais que deixaram de existir no console. Se houver falhas, execute novamente para retomar a partir das cópias concluídas. A substituição de um arquivo só ocorre após o download completo.

## Ritmo das consultas

Com um índice existente, o aplicativo continua conferindo todas as subpastas. A data de uma pasta pode permanecer igual quando o conteúdo de um arquivo muda. Cada listagem termina antes da próxima, e o cálculo dos hashes locais aproveita o intervalo entre consultas.

O primeiro descanso dura 1,5 s. Após duas respostas seguidas de até 120 ms cada ou três de até 180 ms cada, o aplicativo pode iniciar uma listagem por segundo. Com três respostas seguidas de até 120 ms cada, o intervalo mínimo entre inícios passa para 750 ms. Nessa etapa, o descanso após cada resposta dura pelo menos 700 ms e pelo menos sete vezes a duração da resposta.

Acima de 120 ms, o aplicativo sai da etapa mais rápida. Acima de 180 ms, volta à pausa de 1,5 s. Uma resposta de 500 ms ou mais ou um erro transitório durante a verificação aumenta a pausa para 3 s pelo restante da execução. O primeiro download também encerra a aceleração.
