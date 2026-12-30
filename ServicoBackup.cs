using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;

namespace PS3Backup;

internal sealed class ServicoBackup(Configuracao config, ClienteWebMan cliente, ResumoBackup resumo,
    IEnumerable<IPAddress>? candidatos = null, TimeProvider? relogio = null)
{
    private readonly TimeProvider _relogio = relogio ?? TimeProvider.System;
    private readonly HashSet<string> _pastasVisitadas = new(StringComparer.Ordinal);
    private readonly IndiceBackup _indice = new(config.PastaRaiz);
    private readonly ConferenciaBackup _conferencia = new();
    private readonly List<(string Categoria, Uri Raiz, string Local)> _perfis = [];
    private readonly List<(Uri Pasta, Dictionary<Uri, ItemWebMan?> Arquivos)> _configuracoes = [];
    private bool _conferindo;

    public async Task ExecutarAsync(CancellationToken cancelamento, bool somenteSaves = false)
    {
        _conferindo = false;
        _pastasVisitadas.Clear();
        _perfis.Clear();
        _configuracoes.Clear();
        _conferencia.Limpar();
        if (_indice.TemRegistros)
            cliente.IniciarIncremental();

        Console.WriteLine($"Verificando conexão com o PS3 em {config.EnderecoPS3}...");
        ConexaoPS3? conexao;
        try
        {
            conexao = await new LocalizadorPS3(cliente).LocalizarAsync(config, cancelamento, candidatos);
        }
        catch (NetworkInformationException ex)
        {
            resumo.RegistrarFalha("Conexão", $"Falha ao consultar as interfaces locais. {ex.Message}");
            return;
        }

        if (conexao == null)
        {
            resumo.RegistrarFalha("Conexão", "PS3 não encontrado. Verifique a rede, o perfil e o webMAN MOD.");
            return;
        }

        cancelamento.ThrowIfCancellationRequested();
        var endereco = conexao.Endereco;
        if (endereco != config.EnderecoPS3)
        {
            Console.WriteLine($"PS3 encontrado em {endereco}");
            try
            {
                config.SalvarEndereco(endereco);
                Console.WriteLine($"Endereço atualizado em {config.Arquivo}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                        or InvalidDataException or ArgumentException)
            {
                resumo.RegistrarFalha("Configuração", $"Não foi possível salvar o novo IP. {ex.Message}", aviso: true);
            }
        }
        Console.WriteLine($"Backup incremental em {config.PastaRaiz}");
        try
        {
            await ExecutarCategoriasAsync(conexao, cancelamento, somenteSaves);
            await ConferirAlteracoesAsync(endereco, cancelamento);
        }
        catch (ConexaoInterrompidaException ex)
        {
            resumo.RegistrarFalha("Conexão", ex.Message);
        }
        finally
        {
            cliente.RegistrarResumo();
            try
            {
                _indice.Salvar();
            }
            catch (Exception ex) when (FalhaDeItem(ex))
            {
                resumo.RegistrarFalha("Índice", $"Falha ao salvar .ps3backup.json. {ex.Message}");
            }
        }
    }

    private async Task ExecutarCategoriasAsync(ConexaoPS3 conexao, CancellationToken cancelamento, bool somenteSaves)
    {
        var endereco = conexao.Endereco;
        foreach (var (categoria, pastaRemota) in new[] { ("Save", "savedata"), ("Trophy", "trophy") })
        {
            if (somenteSaves && categoria != "Save")
                return;
            var destinoCategoria = Path.Combine(config.PastaRaiz, categoria);
            try
            {
                Directory.CreateDirectory(destinoCategoria);
                HistoricoSave.ExigirPastaNormal(destinoCategoria);
                if (categoria == "Trophy")
                    OrganizadorTrofeus.ConferirPerfil(destinoCategoria, config.Perfis, _indice);
            }
            catch (Exception ex) when (FalhaDeItem(ex))
            {
                resumo.RegistrarFalha(categoria, ex.Message);
                continue;
            }
            foreach (var perfil in config.Perfis)
            {
                var raiz = new Uri(endereco, $"/dev_hdd0/home/{perfil}/{pastaRemota}/");
                var local = destinoCategoria;
                if (config.Perfis.Length > 1)
                    local = Path.Combine(local, perfil);

                _perfis.Add((categoria, raiz, local));
                // Aproveita a listagem já recebida durante a verificação do console.
                await BaixarPastaAsync(categoria, raiz, raiz, local, cancelamento,
                    raiz == conexao.Pasta ? conexao.Itens : null,
                    trofeus: categoria == "Trophy" ? new OrganizadorTrofeus(local, perfil) : null);
            }
            if (categoria == "Trophy")
                GravarGuia(destinoCategoria, () => GuiasRestauracao.Trofeus(endereco, config.Perfis));
        }

        var arquivos = new List<ItemWebMan>();
        var configurados = config.ArquivosWebMan.Select(rota => new Uri(endereco, rota));
        foreach (var grupo in configurados.GroupBy(url => new Uri(url, ".")))
        {
            Console.WriteLine($"[WebMan] Verificando configurações em {grupo.Key.AbsolutePath}");
            // Uma consulta por pasta em cada passagem, limitada às rotas configuradas.
            List<ItemWebMan>? listagem = null;
            try
            {
                var html = await cliente.LerPastaAsync(grupo.Key, cancelamento);
                listagem = WebManParser.Listar(html, grupo.Key, grupo.Key).ToList();
            }
            catch (Exception ex) when (FalhaDeItem(ex))
            {
                Console.WriteLine($"[AVISO] [WebMan] Sem listagem de {grupo.Key.AbsolutePath}. " +
                                  $"Os arquivos configurados serão baixados diretamente. {ex.Message}");
            }
            var selecionados = grupo.ToDictionary(url => url,
                url => listagem?.FirstOrDefault(item => !item.Pasta && item.Url == url));
            foreach (var (url, item) in selecionados)
                arquivos.Add(item ?? new ItemWebMan(url, WebManParser.NomeLocal(url), false));
            if (listagem != null)
                _configuracoes.Add((grupo.Key, selecionados));
        }

        var pastaWebMan = Path.Combine(config.PastaRaiz, "WebMan");
        await BaixarItensAsync("WebMan", new Uri(endereco, "/dev_hdd0/"), pastaWebMan, arquivos, cancelamento);
        if (!arquivos.Any(item => item.Nome.Equals(GuiasRestauracao.Nome, StringComparison.OrdinalIgnoreCase)))
            GravarGuia(pastaWebMan, () => GuiasRestauracao.WebMan(endereco, config.ArquivosWebMan));
    }

    private async Task ConferirAlteracoesAsync(Uri endereco, CancellationToken token)
    {
        // Uma única rodada. Se o jogo continuar gravando, a validação do save
        // preserva o histórico e deixa nova tentativa para o próximo ciclo.
        token.ThrowIfCancellationRequested();
        _conferindo = true;
        _pastasVisitadas.Clear();
        Console.WriteLine($"[Conferência] {cliente.Listagens} listagens recebidas. Procurando alterações durante o backup...");
        foreach (var (pasta, arquivos) in _configuracoes)
        {
            var atuais = await LerListagemAsync("WebMan", pasta, pasta, token);
            if (atuais == null)
                continue;
            // Mesmo na segunda leitura, só considerar os arquivos configurados.
            var alterados = new List<ItemWebMan>();
            foreach (var (url, anterior) in arquivos)
            {
                var item = atuais.FirstOrDefault(i => !i.Pasta && i.Url == url);
                if (item != null && (item != anterior || _indice.PrecisaReler(item)))
                    alterados.Add(item);
                else if (item == null && anterior != null)
                    Console.WriteLine($"[WebMan] {url.AbsolutePath} saiu da listagem. Cópia local preservada.");
            }
            if (alterados.Count > 0)
                await BaixarItensAsync("WebMan", new Uri(endereco, "/dev_hdd0/"),
                    Path.Combine(config.PastaRaiz, "WebMan"), alterados, token);
        }

        // Deixa os saves por último para incluir gravações feitas nas outras categorias.
        foreach (var (categoria, raiz, local) in _perfis.OrderBy(p => p.Categoria == "Save"))
        {
            token.ThrowIfCancellationRequested();
            var alterados = await _conferencia.SelecionarAsync(raiz, _indice,
                (escopo, url) => LerListagemAsync(categoria, escopo, url, token), token);
            if (alterados.Count == 0)
                continue;

            Console.WriteLine($"[{categoria}] Reavaliando {alterados.Count} item(ns) em {raiz.AbsolutePath}");
            try
            {
                var destino = Path.Combine(config.PastaRaiz, categoria);
                HistoricoSave.ExigirPastaNormal(destino);
                if (categoria == "Trophy")
                    OrganizadorTrofeus.ConferirPerfil(destino, config.Perfis, _indice);
            }
            catch (Exception ex) when (FalhaDeItem(ex))
            {
                resumo.RegistrarFalha(categoria, ex.Message);
                continue;
            }
            var perfil = raiz.Segments[^2].TrimEnd('/');
            await BaixarPastaAsync(categoria, raiz, raiz, local, token, alterados,
                trofeus: categoria == "Trophy" ? new OrganizadorTrofeus(local, perfil) : null);
        }
    }

    private async Task<List<ItemWebMan>?> LerListagemAsync(string categoria, Uri raiz, Uri url,
        CancellationToken cancelamento, bool primeiraRaizSaves = false)
    {
        try
        {
            var html = await cliente.LerPastaAsync(url, cancelamento);
            return WebManParser.Listar(html, url, raiz).ToList();
        }
        catch (HttpRequestException ex) when (primeiraRaizSaves && ex.StatusCode == HttpStatusCode.NotFound)
        {
            // O primeiro save pode criar a própria raiz. Se continuar ausente,
            // a conferência registra o 404 uma única vez.
            Console.WriteLine($"[Save] {url.AbsolutePath} ainda não existe. Conferindo novamente no fim do ciclo.");
            _conferencia.Registrar(raiz, url, []);
            return null;
        }
        catch (Exception ex) when (FalhaDeItem(ex))
        {
            RegistrarErro(categoria, url, ex);
            return null;
        }
    }

    private async Task BaixarPastaAsync(string categoria, Uri raiz, Uri url, string local,
        CancellationToken cancelamento, List<ItemWebMan>? itens = null, AtualizacaoSave? save = null,
        OrganizadorTrofeus? trofeus = null)
    {
        if (!_pastasVisitadas.Add(url.AbsoluteUri))
            return;

        Console.WriteLine($"[{categoria}] Pasta {url.AbsolutePath}");
        if (_conferindo)
            itens ??= _conferencia.Reutilizar(url);
        itens ??= await LerListagemAsync(categoria, raiz, url, cancelamento,
            primeiraRaizSaves: !_conferindo && categoria == "Save" && save == null);
        if (itens == null)
            return;

        if (!_conferindo)
            _conferencia.Registrar(raiz, url, itens);
        save?.RegistrarListagem(url, local, itens);
        await BaixarItensAsync(categoria, raiz, local, itens, cancelamento, save, trofeus);
    }

    private async Task BaixarItensAsync(string categoria, Uri raiz, string pasta,
        List<ItemWebMan> itens, CancellationToken cancelamento, AtualizacaoSave? save = null,
        OrganizadorTrofeus? trofeus = null)
    {
        OrganizadorSaves? organizador = null;
        try
        {
            if (save == null)
                Directory.CreateDirectory(pasta);
            if (Directory.Exists(pasta))
                HistoricoSave.ExigirPastaNormal(pasta);
            if (trofeus != null && config.Perfis.Length == 1 && itens.Count > 0)
                OrganizadorTrofeus.VincularPerfil(pasta, config.Perfis[0]);
            trofeus?.OrganizarExistentes(resumo, cancelamento);
            if (categoria == "Save" && save == null)
            {
                organizador = new OrganizadorSaves(pasta, raiz.Segments[^2].TrimEnd('/'), config.LimiteQuarentena);
                organizador.OrganizarExistentes(resumo, cancelamento);
            }
        }
        catch (Exception ex) when (FalhaDeItem(ex))
        {
            resumo.RegistrarFalha(categoria, $"{pasta} | {ex.Message}");
            _conferencia.Ignorar(raiz);
            return;
        }

        // Verifica todos os candidatos antes da primeira gravação no destino.
        foreach (var grupo in itens.GroupBy(i => i.Nome, StringComparer.OrdinalIgnoreCase))
        {
            cancelamento.ThrowIfCancellationRequested();
            var item = grupo.First();
            var caminho = Path.Combine(pasta, item.Nome);
            if ((trofeus != null && OrganizadorTrofeus.NomeDeControle(item.Nome)) ||
                (organizador != null && item.Nome.EndsWith(HistoricoSave.SufixoMigracao, StringComparison.OrdinalIgnoreCase)))
            {
                resumo.RegistrarFalha(categoria, $"Nome reservado para o histórico local em {caminho}.");
                continue;
            }
            if (grupo.Any(outro => outro != item))
            {
                resumo.RegistrarFalha(categoria, $"Conflito de nomes em {caminho}. Nenhum candidato foi copiado.");
                continue;
            }

            var falhas = resumo.Falhas;
            try
            {
                if (item.Pasta)
                {
                    if (organizador != null)
                    {
                        var perfil = raiz.Segments[^2].TrimEnd('/');
                        caminho = organizador.Localizar(item.Nome);
                        using var jogo = new AtualizacaoSave(caminho, perfil, config.LimiteQuarentena, _relogio);
                        await BaixarPastaAsync(categoria, item.Url, item.Url, jogo.Atual, cancelamento, save: jogo);
                        if (resumo.Falhas == falhas)
                        {
                            try
                            {
                                await jogo.ConfirmarAsync(cliente, item.Url, _indice, resumo, cancelamento);
                            }
                            catch (InvalidDataException ex)
                            {
                                resumo.RegistrarRejeicao(item.Nome, ex.Message);
                            }
                            // O guia fica ao lado das versões, nunca nos dados de uma versão.
                            if (Directory.Exists(caminho) && (!jogo.TemCopia || jogo.Atual != caminho))
                            {
                                caminho = organizador.Agrupar(caminho);
                                var titulo = Path.GetDirectoryName(caminho)!;
                                if (titulo != pasta)
                                    GravarGuia(titulo, GuiasRestauracao.Jogo);
                                GravarGuia(caminho, () => GuiasRestauracao.Save(item.Url, perfil));
                            }
                        }
                    }
                    else if (trofeus != null)
                    {
                        var colecao = OrganizadorTrofeus.EhColecao(item.Nome);
                        if (colecao)
                            caminho = trofeus.Localizar(item.Nome);
                        await BaixarPastaAsync(categoria, item.Url, item.Url, caminho, cancelamento);
                        // Uma coleção nova só tem título depois de receber os metadados.
                        if (colecao && Directory.Exists(caminho))
                            trofeus.Agrupar(caminho);
                    }
                    else
                        await BaixarPastaAsync(categoria, raiz, item.Url, caminho, cancelamento, save: save);
                    continue;
                }

                if (File.Exists(caminho) && File.GetAttributes(caminho).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException($"Link local inesperado em {caminho}.");
                if (save is not { TemCopia: false } && await _indice.EstaAtualizadoAsync(item, caminho, cancelamento))
                {
                    resumo.RegistrarInalterado(item.Url);
                    continue;
                }
                if (save != null)
                {
                    save.Planejar(item, caminho);
                    continue;
                }
                Console.WriteLine($"[{categoria}] Baixando {caminho}");
                var inicioCopia = _relogio.GetUtcNow().UtcDateTime;
                var bytes = await cliente.BaixarArquivoAsync(item, caminho, cancelamento);
                resumo.RegistrarDownload(item.Url, bytes);
                await _indice.RegistrarAsync(item, caminho, inicioCopia, cancelamento);
            }
            catch (Exception ex) when (FalhaDeItem(ex))
            {
                RegistrarErro(categoria, item.Url, ex);
            }
            finally
            {
                if (!_conferindo && item.Pasta && resumo.Falhas > falhas)
                    _conferencia.Ignorar(item.Url);
            }
        }
    }

    private void GravarGuia(string pasta, Func<string> gerar)
    {
        if (!Directory.Exists(pasta))
            return;
        try
        {
            HistoricoSave.ExigirPastaNormal(pasta);
            GuiasRestauracao.Gravar(pasta, gerar());
        }
        catch (Exception ex) when (FalhaDeItem(ex))
        {
            resumo.RegistrarFalha("Guia de restauração", $"{pasta} | {ex.Message}", aviso: true);
        }
    }

    private static bool FalhaDeItem(Exception ex) => ex is HttpRequestException or TimeoutException
        or IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException;

    private void RegistrarErro(string categoria, Uri url, Exception ex) =>
        resumo.RegistrarFalha(categoria, $"{url.AbsolutePath} | {ex.Message}",
            ex is HttpRequestException { StatusCode: HttpStatusCode.NotFound });
}
