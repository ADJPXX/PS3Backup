using System.Text;

namespace PS3Backup;

internal static class GuiasRestauracao
{
    internal const string Nome = "COMO RESTAURAR.txt";
    private const string Assinatura = "PS3Backup | Guia de restauração | ";

    private static bool PodeLerGuia(FileInfo arquivo) => arquivo.Exists && arquivo.Length <= 65536 &&
        !arquivo.Attributes.HasFlag(FileAttributes.ReparsePoint);

    public static bool EhGuiaDeSave(string caminho) =>
        Path.GetFileName(caminho).Equals(Nome, StringComparison.OrdinalIgnoreCase) &&
        PodeLerGuia(new FileInfo(caminho)) && File.ReadLines(caminho).FirstOrDefault() == Assinatura + "Save";

    internal static bool SomenteDadosEGuia(string pasta, string dados, string texto)
    {
        HistoricoSave.ExigirPastaNormal(pasta);
        foreach (var entrada in Directory.EnumerateFileSystemEntries(pasta))
        {
            if (entrada.Equals(dados, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!Path.GetFileName(entrada).Equals(Nome, StringComparison.OrdinalIgnoreCase) ||
                !PodeLerGuia(new FileInfo(entrada)) || File.ReadAllText(entrada) != texto)
                return false;
        }
        return true;
    }

    private static string Ftp(Uri endereco) => $"""
        CONEXÃO POR FTP NO FILEZILLA CLIENT OU WINSCP

        1. Feche o jogo e volte ao menu do PS3. No PC, escolha Sair no ícone
           do PS3Backup. Mantenha o programa fechado até terminar a conferência.
        2. Use uma rede local de confiança. Confira o IP atual do console e se
           o serviço FTP do webMAN MOD está ativo. O FTP comum não cifra os dados.
           Não exponha a porta na internet.
        3. No FileZilla Client, abra Arquivo > Gerenciador de Sites > Novo site.
           No WinSCP, abra Nova sessão. Use os seguintes dados.

           Protocolo    FTP
           Host         {endereco.Host} (último endereço conhecido, sem http://)
           Porta        21 por padrão ou a porta FTP configurada no webMAN
           Acesso       Anônimo se o servidor permitir. Se houver senha, use
                        o acesso normal com o usuário FTP (por exemplo, anonymous
                        no webMAN MOD) e a senha definida no console.
                        Não use a senha da sua conta da PSN.

           Para o FTP comum do webMAN, selecione FTP simples, sem TLS.
           Use modo passivo e tipo de transferência Binário. No FileZilla,
           em Editar > Configurações > Transferências, limite a 1 transferência
           simultânea. Isso reduz a carga sobre o PS3.
        4. Conecte. No FileZilla, o lado esquerdo é o PC e o direito é o PS3.
           Para guardar o estado atual, baixe da direita para a esquerda em
           uma pasta separada, fora do backup. Confira a cópia antes de enviar.
           No FileZilla, clique com o botão direito no item remoto e escolha
           Baixar. Para restaurar, abra o destino à direita, selecione a cópia
           local à esquerda e use o botão direito > Enviar (Upload).
        5. Espere a fila esvaziar, confira se houve falhas e compare os tamanhos
           em bytes. Se a conexão cair, reconecte e confira o destino antes de
           continuar. Nunca envie este TXT, arquivos .json de controle ou .tmp.
        """;

    public static string Jogo() => $"""
        {Assinatura}Jogo

        Cada subpasta deste jogo tem o nome original de um save no PS3.
        Abra a subpasta desejada e leia o COMO RESTAURAR.txt dentro dela.
        Ele informa o perfil, o destino exato e as instruções de restauração.

        Escolha uma única versão no formato DD_MM_AAAA - HH_MM_SS.
        Para uma cópia protegida, abra Protegido e a data desejada.
        Não misture versões nem envie esta pasta de jogo ou os guias para o PS3.
        """;

    internal static string SaveLocal(Uri endereco, string perfil, string pasta)
    {
        var id = Path.GetFileName(pasta);
        var raiz = new Uri(endereco, $"/dev_hdd0/home/{perfil}/savedata/");
        var guia = new FileInfo(Path.Combine(pasta, Nome));
        if (PodeLerGuia(guia))
        {
            // O Windows remove alguns caracteres do nome original. Ao reorganizar
            // sem o PS3, só reutilize o destino se bater com o perfil e o ID local.
            var linhas = File.ReadLines(guia.FullName).Take(5).ToArray();
            var prefixo = $"Destino no PS3            {raiz.AbsolutePath}";
            if (linhas.Length == 5 && linhas[0] == Assinatura + "Save" &&
                linhas[4].StartsWith(prefixo, StringComparison.Ordinal) && linhas[4].EndsWith('/') &&
                linhas[4].Length > prefixo.Length + 1)
            {
                var nome = linhas[4][prefixo.Length..^1];
                if (!nome.Any(char.IsControl) &&
                    Uri.TryCreate(raiz, Uri.EscapeDataString(nome) + "/", out var original) &&
                    WebManParser.NoEscopo(raiz, original) &&
                    WebManParser.NomeLocal(original).Equals(id, StringComparison.OrdinalIgnoreCase))
                    return Save(original, perfil);
            }
        }
        return Save(new Uri(raiz, Uri.EscapeDataString(id) + "/"), perfil);
    }

    public static string Save(Uri pastaRemota, string perfil)
    {
        var destino = Uri.UnescapeDataString(pastaRemota.AbsolutePath.TrimEnd('/'));
        var jogo = destino[(destino.LastIndexOf('/') + 1)..];
        if (destino.Any(char.IsControl))
            throw new InvalidDataException("O nome remoto contém caracteres de controle.");

        return $"""
            {Assinatura}Save

            Pasta original do save    {jogo}
            Perfil de origem          {perfil}
            Destino no PS3            {destino}/

            ESCOLHA UMA ÚNICA VERSÃO

            Feche o jogo e saia do PS3Backup pela bandeja. Guarde uma cópia do
            save atual antes de substituí-lo. Use o mesmo usuário no PS3.
            Escolha a pasta de data anterior ao problema. O nome segue o formato
            DD_MM_AAAA - HH_MM_SS no horário local do PC. A primeira versão
            migrada usa a data da pasta antiga. A data não garante que o jogo abra.
            No formato antigo, os arquivos ficam diretamente na pasta do jogo.
            Nesse caso, use apenas os arquivos e subpastas originais do save.

            Se você já testou uma versão no jogo, pode guardá-la pela opção
            Proteger save saudável da bandeja. Selecione a pasta com a data.
            Para restaurar essa cópia, abra Protegido e a data escolhida.
            Ela fica fora da rotação automática das três versões mais recentes.
            Evite as cópias em Quarentena. Consulte o DIAGNOSTICO.txt da data
            para entender o alerta. Não envie essas pastas de controle ao PS3.

            Trabalhe com uma cópia fora do histórico. Copie todo o CONTEÚDO da
            versão escolhida, incluindo subpastas, para uma pasta vazia chamada
            {jogo}

            Confira se PARAM.SFO está diretamente nessa pasta. Preserve PARAM.PFD,
            ICON0.PNG e todos os demais arquivos presentes. Não misture versões.
            Não envie a pasta com o título do jogo, a pasta com a data,
            .versoes.json ou este guia.

            OPÇÃO 1 — PENDRIVE

            1. Use um pendrive FAT32 reconhecido pelo PS3. Na raiz do pendrive,
               crie PS3 e, dentro dela, SAVEDATA. Coloque a pasta preparada ali.
               O caminho esperado para o arquivo de identificação é
               PS3\SAVEDATA\{jogo}\PARAM.SFO
            2. Conecte o pendrive ao PS3. No usuário original, abra Jogo >
               Utilitário de dados salvos (PS3) > dispositivo USB.
            3. Selecione o save, pressione Triângulo e escolha Copiar. Confira o
               jogo e o perfil antes de confirmar a substituição. Alguns jogos
               restringem a cópia. Se não reconhecer o save, não apague o atual.

            OPÇÃO 2 — RESTAURAÇÃO MANUAL PELA REDE

            {Ftp(pastaRemota)}

            TROCA DO SAVE DEPOIS DE CONECTAR

            1. No lado do PS3, abra a pasta do perfil
               /dev_hdd0/home/{perfil}/savedata/
            2. Se já houver uma pasta do jogo, baixe-a inteira para o PC como
               reserva. Não prossiga sem confirmar que essa reserva está completa.
            3. No PC, dê à cópia de trabalho um nome temporário livre, como
               {jogo}.envio
               Envie essa pasta para savedata. Confira os arquivos antes da troca.
               Se o servidor impedir a gravação ou a troca de nome, pare.
            4. Renomeie a pasta antiga para um nome de reserva livre. Renomeie a
               temporária para o nome original indicado no início deste guia.
               Se a troca falhar, devolva o nome original à pasta antiga.
               O resultado precisa ser
               {destino}/PARAM.SFO
            5. Desconecte o FTP e confira o save no usuário original. Se o jogo
               não reconhecer o progresso, saia sem salvar e recoloque a reserva.
               A cópia direta por FTP não corrige dados corrompidos nem vínculos
               com outra conta. Mantenha a reserva fora de savedata para o
               programa não tratá-la como outro save. Só reabra o PS3Backup
               depois de conferir o resultado.
            """;
    }

    public static string JogoTrofeus(string perfil) => $"""
        {Assinatura}Coleção de troféus

        Perfil de origem    {perfil}
        Destino no PS3      /dev_hdd0/home/{perfil}/trophy/

        O nome do jogo serve apenas para organizar o backup no computador.
        Ao preparar a coleção completa, copie cada pasta NPWR... desta pasta
        diretamente para a raiz de trophy, ao lado das outras pastas NPWR...
        e de _TROPSYS_ do mesmo perfil. Não envie este guia nem a pasta do jogo.
        Leia o COMO RESTAURAR.txt na raiz de Trophy antes de fazer a transferência.
        """;

    // Versões antigas só identificavam o dono da coleção sem subpasta no guia.
    internal static string? PerfilTrofeusAnterior(string raiz)
    {
        var arquivo = new FileInfo(Path.Combine(raiz, Nome));
        if (!PodeLerGuia(arquivo))
            return null;
        var linhas = File.ReadLines(arquivo.FullName).Take(4).ToArray();
        const string prefixo = @"Trophy\  ->  /dev_hdd0/home/";
        const string sufixo = "/trophy/";
        if (linhas.Length != 4 || linhas[0] != Assinatura + "Trophy" ||
            linhas[3].Length != prefixo.Length + 8 + sufixo.Length ||
            !linhas[3].StartsWith(prefixo, StringComparison.Ordinal) ||
            !linhas[3].EndsWith(sufixo, StringComparison.Ordinal))
            return null;

        var perfil = linhas[3][prefixo.Length..^sufixo.Length];
        return perfil.All(char.IsAsciiDigit) ? perfil : null;
    }

    public static string Trofeus(Uri endereco, string[] perfis)
    {
        var pastas = string.Join(Environment.NewLine, perfis.Select(id =>
        {
            var local = perfis.Length == 1 ? "Trophy" : Path.Combine("Trophy", id);
            return $@"{local}\  ->  /dev_hdd0/home/{id}/trophy/";
        }));
        return $"""
            {Assinatura}Trophy

            Pastas locais e destinos originais no PS3
            {pastas}

            Use o mesmo console, perfil e conta de origem. A pasta Trophy guarda
            uma cópia incremental. Ela pode conter arquivos de momentos diferentes.
            Não há três versões por jogo nesta categoria.

            COMO PREPARAR A ESTRUTURA ORIGINAL

            1. No PC, crie uma pasta vazia chamada trophy fora do backup.
            2. Abra cada pasta de jogo do perfil escolhido. Copie as pastas
               NPWR... inteiras para dentro de trophy, sem a pasta do jogo.
               Exemplo para GTA IV
               GTA IV\NPWR00132_00\  ->  trophy\NPWR00132_00\
            3. Copie também _TROPSYS_ e as demais pastas e arquivos originais
               da raiz desse perfil para o mesmo nível. Não copie os guias.
               Se houver dois diretórios com o mesmo ID, pare e confira a origem.
            4. Confira se _TROPSYS_ e todas as pastas NPWR... estão lado a lado.
               O nome do jogo só existe no PC. Não o envie ao console.

            TROFÉUS JÁ SINCRONIZADOS

            Se você já usa a PSN nesse console e os troféus foram sincronizados,
            prefira a conta original. Abra PlayStation Network > Coleção de troféus,
            pressione Triângulo e escolha Sincronizar com servidor. Confira a coleção.
            A sincronização não recupera troféus que nunca chegaram ao servidor.

            CÓPIA LOCAL POR FTP — PROCEDIMENTO AVANÇADO

            A cópia de arquivos não garante que o banco de dados do PS3 reconheça
            os troféus. Uma restauração antiga pode perder conquistas recentes.
            Se a origem estiver incompleta ou o perfil for diferente, pare aqui.

            {Ftp(endereco)}

            RECUPERAÇÃO DO PERFIL DEPOIS DE CONECTAR

            1. Feche a coleção de troféus. Não sincronize durante a transferência.
               Identifique o perfil no mapa acima. Baixe a pasta trophy atual
               inteira para um local separado no PC e verifique a reserva.
            2. Prepare uma pasta temporária ao lado da pasta trophy no PS3.
               Envie para ela apenas o conteúdo da pasta preparada no PC, mantendo
               a estrutura completa, inclusive as pastas NPWR... e _TROPSYS_.
               Não crie trophy/trophy, nem coloque o ID do usuário dentro de trophy.
            3. Não misture o índice _TROPSYS_ com pastas de outra conta ou cópia.
               Se houver falhas, arquivos ausentes ou dados em uso, não substitua
               a coleção atual. Não force a troca se o sistema bloquear a pasta.
            4. Depois de conferir a transferência, renomeie a pasta original para
               um nome de reserva livre e a temporária para trophy. Se falhar,
               devolva o nome original à reserva. Não exclua a reserva.
            5. Encerre o FTP, reinicie o PS3 e confira a coleção antes de qualquer
               sincronização. Se aparecerem erros, volte à cópia anterior com o
               PS3Backup fechado. Evite reconstruir o banco de dados por tentativa.
            """;
    }

    public static string WebMan(Uri endereco, string[] rotas)
    {
        var arquivos = string.Join(Environment.NewLine, rotas.Select(rota =>
        {
            var url = new Uri(endereco, rota);
            var destino = Uri.UnescapeDataString(url.AbsolutePath);
            if (destino.Any(char.IsControl))
                throw new InvalidDataException("O caminho de configuração contém caracteres de controle.");
            return $@"WebMan\{WebManParser.NomeLocal(url)}  ->  {destino}";
        }));
        return $"""
            {Assinatura}WebMan

            Arquivos configurados no PC e destinos originais no PS3
            {arquivos}

            Se houver uma pasta dev_hdd0-xmlhost, consulte o COMO RESTAURAR.txt
            dentro dela para recuperar o menu e os recursos de game_plugin.

            Restaure apenas arquivos que estejam presentes no backup e cuja origem
            você reconheça. Prefira a mesma versão do webMAN MOD e o mesmo console.
            Este backup não reinstala o plugin. O arquivo wm_config.bin pode conter
            senha do FTP, restrições de acesso e ajustes de ventilação. Não o divulgue.
            Antes da troca, tenha um modo de recuperar a reserva no próprio console
            caso o FTP seja desativado pela configuração restaurada.

            {Ftp(endereco)}

            TROCA DA CONFIGURAÇÃO DEPOIS DE CONECTAR

            1. No painel local, abra WebMan. No painel remoto, abra somente a
               pasta de destino indicada acima para o arquivo escolhido.
            2. Baixe o arquivo atual do console para uma pasta de reserva no PC.
               Confira a cópia. Não substitua /dev_hdd0/tmp/ inteira.
            3. Faça uma cópia de trabalho com um nome temporário livre, por
               exemplo wm_config.bin.envio. Envie essa cópia para o destino.
               Compare o tamanho com o original no PC e confira a fila.
               Não envie a pasta WebMan nem este guia.
            4. Renomeie o arquivo atual do PS3 para um nome de reserva livre.
               Renomeie o arquivo temporário para o nome exato do destino.
               Se a troca falhar, devolva o nome original à reserva.
            5. Para wm_config.bin, encerre o FTP e reinicie o PS3 sem salvar as
               configurações antigas pelo menu. Confira a ventilação, o acesso à
               rede e as opções do webMAN MOD. A porta e a senha podem ter mudado.
               Em caso de problema, recoloque a reserva e reinicie novamente.
            6. Só reabra o PS3Backup depois da conferência. Os arquivos de WebMan
               têm uma única cópia incremental. Guarde a reserva separadamente.
            """;
    }

    public static string Xmb(Uri endereco) => $"""
        {Assinatura}XMB

        Origem da leitura no PS3      {PersonalizacaoXmb.Flash}
        Pasta local e destino de restauração no PS3
        XMB\dev_flash-xmb\xmb\  ->  {PersonalizacaoXmb.DestinoFlash}

        ANTES DE ALTERAR A FLASH

        Um XML incompatível ou incompleto pode impedir a inicialização da XMB.
        Confirme a mesma versão e variante do firmware (CFW) de origem. Depois
        de atualizar o CFW, não grave os XMLs antigos sobre os da nova versão.
        O PS3Backup só faz a leitura. Ele não habilita a escrita na flash.

        1. Guarde uma reserva dos arquivos atuais do console fora deste backup.
           Confirme que tem como recuperá-los mesmo se o menu não abrir.
        2. Para o submenu do PS Vita, confira primeiro game_plugin\mygames.xml
           e restaure {PersonalizacaoXmb.Menu}
           seguindo o guia em XMB\dev_hdd0-xmlhost.
        3. Confira as falhas em PS3Backup.log. A cópia incremental pode conter
           arquivos de ciclos diferentes. Para as categorias Jogo e Rede,
           confirme a presença e a compatibilidade destes quatro arquivos
           antes de selecionar o que precisa restaurar.

           category_game.xml           category_game_tool2.xml
           category_network.xml        category_network_tool2.xml

        {Ftp(endereco)}

        RESTAURAÇÃO MANUAL DA XMB

        1. Só prossiga se souber habilitar e desabilitar a escrita na flash e
           tiver verificado a reserva. Se /dev_blind não estiver disponível
           para escrita, pare. Não tente gravar em /dev_flash.
        2. Abra xmb no PC e o destino indicado acima no PS3. Envie apenas
           os arquivos necessários, um por vez, sem criar xmb/xmb. Não apague
           a pasta de destino. Compare os arquivos enviados com a cópia local
           baixando-os de volta em uma pasta separada.
        3. Se houver falha, recupere os originais e confira antes de reiniciar.
           Desabilite a escrita na flash ao terminar. Depois da conferência,
           reinicie e teste Jogo, Rede e o submenu do PS Vita. Confira se o
           mmCM abre pelo submenu e se os jogos instalados aparecem uma só vez.
        """;

    public static string MenuXmb(Uri endereco) => $"""
        {Assinatura}XMB — Menu personalizado

        Arquivo local e destino original no PS3
        XMB\dev_hdd0-xmlhost\custom_menu.xml  ->  {PersonalizacaoXmb.Menu}

        Este arquivo define o submenu personalizado do PS Vita. O mesmo arquivo
        também fica em WebMan\dev_hdd0-xmlhost\xmlhost. Restaure uma única
        cópia. Se elas divergirem, confira a origem e o registro antes de seguir.

        {Ftp(endereco)}

        RESTAURAÇÃO DO MENU DEPOIS DE CONECTAR

        1. Abra {PersonalizacaoXmb.Xmlhost} no PS3. Guarde o custom_menu.xml
           atual em uma pasta separada no PC. Confira se os recursos usados pelo
           menu, em especial game_plugin/mygames.xml, estão disponíveis.
        2. Envie apenas custom_menu.xml com um nome temporário livre. Confira
           os bytes, renomeie o arquivo atual para um nome de reserva e dê ao
           novo arquivo o nome custom_menu.xml. Se a troca falhar, recoloque
           o anterior. Esta etapa não exige escrita na flash.
        3. Restaure o menu antes dos XMLs da XMB que fazem referência a ele.
           Se necessário, consulte o guia em XMB\dev_flash-xmb. O XML não
           instala o multiMAN nem o webMAN MOD. Confira o submenu após reiniciar.
        """;

    public static string Xmlhost(Uri endereco) => $"""
        {Assinatura}WebMan — xmlhost

        Pasta local e destino original no PS3
        WebMan\dev_hdd0-xmlhost\xmlhost\  ->  {PersonalizacaoXmb.Xmlhost}

        Esta cópia inclui as subpastas de xmlhost, como game_plugin, com os
        menus e recursos do webMAN MOD. Prefira a mesma versão do plugin e o
        mesmo console. Alguns arquivos, como listas de jogos, podem ser gerados
        novamente pelo webMAN. Confira se correspondem à instalação atual.

        {Ftp(endereco)}

        RESTAURAÇÃO DE XMLHOST DEPOIS DE CONECTAR

        1. Baixe a pasta xmlhost atual do PS3 para outro local no PC e confira
           a reserva. Não substitua a pasta /dev_hdd0/ inteira.
        2. Abra xmlhost nos dois lados. Envie o conteúdo necessário mantendo
           os nomes e subpastas originais. Não crie xmlhost/xmlhost. Confira
           a fila e os tamanhos. Exemplo de destino para o menu do webMAN
           {PersonalizacaoXmb.Xmlhost}game_plugin/mygames.xml
        3. Se incluir custom_menu.xml, não envie também a cópia da pasta XMB.
           Confira esse arquivo antes de restaurar os XMLs da flash.
        4. Se houver falhas, recoloque a reserva. Encerre o FTP, reinicie o
           console e confira os menus antes de reabrir o PS3Backup.
        """;

    public static void Gravar(string pasta, string texto, string? destinoRestauracao = null)
    {
        var caminho = Path.Combine(pasta, Nome);
        GravarTexto(caminho, texto);
        if (destinoRestauracao == null)
            return;

        // Só substitui o marcador manual se o guia correto estiver no disco.
        // Notas pessoais, links e guias de terceiros permanecem intactos.
        var marcador = new FileInfo(Path.Combine(pasta, "path.txt"));
        if (!marcador.Exists || marcador.Length > 512 || marcador.Attributes.HasFlag(FileAttributes.ReparsePoint))
            return;
        var guia = new FileInfo(caminho);
        if (!PodeLerGuia(guia) || File.ReadAllText(caminho) != texto)
            return;
        var anterior = File.ReadAllText(marcador.FullName).Trim();
        if (anterior == destinoRestauracao || anterior == destinoRestauracao.TrimEnd('/'))
        {
            marcador.Delete();
            Console.WriteLine($"[Guia] Caminho de path.txt incorporado em {caminho}");
        }
    }

    private static void GravarTexto(string caminho, string texto)
    {
        var existe = File.Exists(caminho);
        if (existe)
        {
            var arquivo = new FileInfo(caminho);
            if (arquivo.Length > 65536 || arquivo.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return;
            var anterior = File.ReadAllText(caminho);
            if (anterior == texto || !anterior.StartsWith(Assinatura, StringComparison.Ordinal))
                return;
        }
        var temporario = $"{caminho}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporario, texto, Encoding.UTF8);
            File.Move(temporario, caminho, overwrite: existe);
            Console.WriteLine($"[Guia] {(existe ? "Atualizado" : "Criado")} em {caminho}");
        }
        finally
        {
            File.Delete(temporario);
        }
    }
}
