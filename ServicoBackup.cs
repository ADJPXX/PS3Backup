using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;

namespace PS3Backup;

internal sealed class ServicoBackup(Configuracao config, ClienteWebMan cliente, ResumoBackup resumo,
    IEnumerable<IPAddress>? candidatos = null)
{
    private readonly HashSet<string> _pastasVisitadas = new(StringComparer.Ordinal);
    private readonly IndiceBackup _indice = new(config.PastaRaiz);

    public async Task ExecutarAsync(CancellationToken cancelamento)
    {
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
            await ExecutarCategoriasAsync(conexao, cancelamento);
        }
        catch (ConexaoInterrompidaException ex)
        {
            resumo.RegistrarFalha("Conexão", ex.Message);
        }
        finally
        {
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

    private async Task ExecutarCategoriasAsync(ConexaoPS3 conexao, CancellationToken cancelamento)
    {
        var endereco = conexao.Endereco;
        foreach (var (categoria, pastaRemota) in new[] { ("Save", "savedata"), ("Trophy", "trophy") })
        {
            foreach (var perfil in config.Perfis)
            {
                var raiz = new Uri(endereco, $"/dev_hdd0/home/{perfil}/{pastaRemota}/");
                var local = Path.Combine(config.PastaRaiz, categoria);
                if (config.Perfis.Length > 1)
                    local = Path.Combine(local, perfil);

                // Aproveita a listagem já recebida durante a verificação do console.
                await BaixarPastaAsync(categoria, raiz, raiz, local, cancelamento,
                    raiz == conexao.Pasta ? conexao.Itens : null);
            }
        }

        var arquivos = new List<ItemWebMan>();
        var configurados = config.ArquivosWebMan.Select(rota => new Uri(endereco, rota));
        foreach (var grupo in configurados.GroupBy(url => new Uri(url, ".")))
        {
            Console.WriteLine($"[WebMan] Verificando configurações em {grupo.Key.AbsolutePath}");
            // Consulta a pasta uma vez, mas só permite baixar as rotas configuradas.
            List<ItemWebMan> listagem = [];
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
            foreach (var url in grupo)
                arquivos.Add(listagem.FirstOrDefault(item => !item.Pasta && item.Url == url)
                    ?? new ItemWebMan(url, WebManParser.NomeLocal(url), false));
        }

        await BaixarItensAsync("WebMan", new Uri(endereco, "/dev_hdd0/"),
            Path.Combine(config.PastaRaiz, "WebMan"), arquivos, cancelamento);
    }

    private async Task BaixarPastaAsync(string categoria, Uri raiz, Uri url, string local,
        CancellationToken cancelamento, List<ItemWebMan>? itens = null)
    {
        if (!_pastasVisitadas.Add(url.AbsoluteUri))
            return;

        Console.WriteLine($"[{categoria}] Pasta {url.AbsolutePath}");
        if (itens == null)
        {
            try
            {
                var html = await cliente.LerPastaAsync(url, cancelamento);
                itens = WebManParser.Listar(html, url, raiz).ToList();
            }
            catch (Exception ex) when (FalhaDeItem(ex))
            {
                RegistrarErro(categoria, url, ex);
                itens = [];
            }
        }

        await BaixarItensAsync(categoria, raiz, local, itens, cancelamento);
    }

    private async Task BaixarItensAsync(string categoria, Uri raiz, string pasta,
        IEnumerable<ItemWebMan> itens, CancellationToken cancelamento)
    {
        try
        {
            Directory.CreateDirectory(pasta);
        }
        catch (Exception ex) when (FalhaDeItem(ex))
        {
            resumo.RegistrarFalha(categoria, $"{pasta} | {ex.Message}");
            return;
        }

        // Dois nomes do PS3 podem ficar iguais no Windows depois da sanitização.
        var destinos = new Dictionary<string, Uri>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in itens)
        {
            cancelamento.ThrowIfCancellationRequested();
            var caminho = Path.Combine(pasta, item.Nome);
            if (!destinos.TryAdd(item.Nome, item.Url))
            {
                if (destinos[item.Nome] != item.Url)
                    resumo.RegistrarFalha(categoria, $"Conflito de nomes em {caminho}. Ignorando {item.Url}.");
                continue;
            }

            if (item.Pasta)
            {
                await BaixarPastaAsync(categoria, raiz, item.Url, caminho, cancelamento);
                continue;
            }

            try
            {
                if (await _indice.EstaAtualizadoAsync(item, caminho, cancelamento))
                {
                    resumo.RegistrarInalterado();
                    continue;
                }
                Console.WriteLine($"[{categoria}] Baixando {caminho}");
                var inicioCopia = DateTime.UtcNow;
                var bytes = await cliente.BaixarArquivoAsync(item, caminho, cancelamento);
                resumo.RegistrarDownload(bytes);
                await _indice.RegistrarAsync(item, caminho, inicioCopia, cancelamento);
            }
            catch (Exception ex) when (FalhaDeItem(ex))
            {
                RegistrarErro(categoria, item.Url, ex);
            }
        }
    }

    private static bool FalhaDeItem(Exception ex) => ex is HttpRequestException or TimeoutException
        or IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException;

    private void RegistrarErro(string categoria, Uri url, Exception ex) =>
        resumo.RegistrarFalha(categoria, $"{url.AbsolutePath} | {ex.Message}",
            ex is HttpRequestException { StatusCode: HttpStatusCode.NotFound });
}
