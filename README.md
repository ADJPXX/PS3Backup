# PS3Backup

Aplicativo para Windows em .NET 10 que copia saves, troféus e configurações do webMAN MOD por HTTP.

## Uso

Coloque `PS3Backup.exe` em uma pasta com permissão de escrita e abra o arquivo. O aplicativo fica na área de notificação do Windows, ao lado do relógio. Ele inicia o primeiro backup imediatamente e repete a cada 10 minutos enquanto estiver aberto. Para usar novamente após reiniciar o Windows, abra o executável.

Clique com o botão direito no ícone para consultar o resultado e o horário do próximo backup, fazer backup agora, abrir a configuração ou o registro e sair. **Sair** cancela o trabalho em andamento e encerra o agendamento. O registro `PS3Backup.log` fica ao lado do executável. Quando atinge 2 MiB, o ciclo seguinte guarda o registro anterior em `PS3Backup.log.1`.

O intervalo é contado entre os inícios das cópias. Se uma cópia durar mais de 10 minutos, os horários vencidos são pulados. **Fazer backup agora** antecipa o próximo ciclo e reinicia a contagem. Só uma instância pode rodar por sessão do Windows.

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
