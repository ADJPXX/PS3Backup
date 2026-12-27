# PS3Backup

Aplicativo de console em .NET 10 para copiar saves, troféus e configurações do webMAN MOD por HTTP.

## Uso

Edite o arquivo `appsettings.json` na pasta do projeto e execute `dotnet run --project PS3Backup.csproj`. Para usar a versão distribuída, extraia todo o ZIP e edite o JSON ao lado de `PS3Backup.exe`. Se o IP configurado ficar indisponível, o aplicativo tenta localizar o webMAN na rede local e grava o endereço encontrado nesse mesmo JSON.

## Backup incremental

O modo incremental é automático. Na primeira execução sem índice, o aplicativo baixa os arquivos e cria `.ps3backup.json` na raiz do destino. Mantenha esse arquivo junto de `Save`, `Trophy` e `WebMan`, inclusive ao mover o backup para outro disco.

Nas execuções seguintes, o aplicativo consulta as listagens do PS3 e compara a data e o tamanho em bytes de cada arquivo com o índice. Antes de pular um download, verifica também o SHA-256 da cópia local. Recupera arquivos ausentes ou danificados e baixa arquivos novos, alterados ou sem metadados confiáveis. O resumo contabiliza os bytes dos arquivos baixados, sem incluir as listagens HTML.

O webMAN pode mostrar datas apenas até o minuto. Se a cópia começou no mesmo minuto que o console exibe, o aplicativo volta a ler esse arquivo na próxima execução. Essa proteção usa o relógio do computador em UTC. Relógios dessincronizados ou mudanças que preservem a data e o tamanho podem impedir a detecção. Para forçar uma nova cópia de um arquivo específico, mova sua cópia local para fora do destino e execute o aplicativo novamente.

O backup mantém os arquivos locais que deixaram de existir no console. Se houver falhas, execute novamente para retomar a partir das cópias concluídas. A substituição de um arquivo só ocorre após o download completo.

## Ritmo das consultas

Com um índice existente, o aplicativo continua conferindo todas as subpastas. A data de uma pasta pode permanecer igual quando o conteúdo de um arquivo muda. Cada listagem termina antes da próxima, e o cálculo dos hashes locais aproveita o intervalo entre consultas.

O primeiro descanso dura 1,5 s. Após duas respostas seguidas de até 120 ms cada ou três de até 180 ms cada, o aplicativo pode iniciar uma listagem por segundo. Com três respostas seguidas de até 120 ms cada, o intervalo mínimo entre inícios passa para 750 ms. Nessa etapa, o descanso após cada resposta dura pelo menos 700 ms e pelo menos sete vezes a duração da resposta.

Acima de 120 ms, o aplicativo sai da etapa mais rápida. Acima de 180 ms, volta à pausa de 1,5 s. Uma resposta de 500 ms ou mais ou um erro transitório durante a verificação aumenta a pausa para 3 s pelo restante da execução. O primeiro download também encerra a aceleração.
