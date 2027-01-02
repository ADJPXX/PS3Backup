using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace PS3Backup;

internal sealed class ConexaoInterrompidaException(Uri url, Exception causa)
    : Exception($"O webMAN parou de responder em {url.AbsolutePath}. Backup interrompido. {causa.Message}", causa);

internal sealed class ClienteWebMan(HttpClient http, TimeSpan timeout, int intervaloListagemMs = 1500)
{
    private const int LimiteListagem = 8 * 1024 * 1024;
    private int _intervaloMs = 200;
    private bool _respondeu;
    private bool _conectado;
    private int _falhasConsecutivas;
    private readonly RitmoListagens _ritmo = new(intervaloListagemMs);
    private readonly bool _detalhar = Environment.GetEnvironmentVariable("PS3BACKUP_DETALHAR_HTTP") == "1";
    private long _fimUltimaResposta;
    private TimeSpan _tempoListagens;
    private TimeSpan _maisLenta;
    private int _retentativas;
    public int Listagens { get; private set; }
    public bool PrecisaDescansar => _retentativas > 0 || _maisLenta >= TimeSpan.FromMilliseconds(500);

    public void RegistrarResumo()
    {
        if (Listagens > 0)
            Console.WriteLine($"[HTTP] {Listagens} listagens | Média {_tempoListagens.TotalMilliseconds / Listagens:F0} ms" +
                              $" | Maior duração {_maisLenta.TotalMilliseconds:F0} ms | {_retentativas} nova(s) tentativa(s)");
    }

    public void IniciarIncremental() => _ritmo.IniciarIncremental();

    public void FalhaDeListagem()
    {
        // Uma tabela inválida só é detectada depois de concluir a resposta HTTP.
        if (_maisLenta >= TimeSpan.FromMilliseconds(500))
            _ritmo.Recuar();
        else
            _ritmo.DesativarAceleracao();
    }

    public Task AguardarGravacaoAsync(CancellationToken token)
    {
        _ritmo.DesativarAceleracao();
        return Task.Delay(intervaloListagemMs == 0 ? 0 : 3000, token);
    }

    private Task AguardarAsync(TimeSpan pausa, CancellationToken token) =>
        Task.Delay(intervaloListagemMs == 0 ? 0 : (int)Math.Ceiling(pausa.TotalMilliseconds), token);

    public Task<string> LerPastaAsync(Uri url, CancellationToken cancelamento, bool descoberta = false) =>
        RequisitarAsync(url, LerHtmlAsync, cancelamento, descoberta);

    private static async Task<string> LerHtmlAsync(HttpContent conteudo, CancellationToken token)
    {
        try
        {
            // O limite também se aplica ao IP já salvo e às respostas sem Content-Length.
            if (conteudo.Headers.ContentLength > LimiteListagem)
                throw new InvalidDataException("A listagem do webMAN excede 8 MiB.");
            await conteudo.LoadIntoBufferAsync(LimiteListagem, token);
            return await conteudo.ReadAsStringAsync(token);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            throw new InvalidDataException("A listagem do webMAN excede 8 MiB.", ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidDataException("Não foi possível decodificar a listagem do webMAN.", ex);
        }
    }

    public Task<long> BaixarArquivoAsync(ItemWebMan item, string caminho, CancellationToken cancelamento)
    {
        _ritmo.DesativarAceleracao();
        return RequisitarAsync(item.Url, (conteudo, token) => GravarAsync(conteudo, caminho, item, token),
            cancelamento);
    }

    public Task<bool> TemConfiguracaoAsync(Uri url, CancellationToken cancelamento) =>
        RequisitarAsync(url, async (conteudo, token) =>
        {
            if (conteudo.Headers.ContentType?.MediaType?.ToLowerInvariant() is not
                ("application/octet-stream" or "application/binary") || conteudo.Headers.ContentLength == 0)
                return false;
            // Um servidor pode responder sem tamanho e encerrar a conexão sem enviar nenhum dado.
            await using var origem = await conteudo.ReadAsStreamAsync(token);
            return await origem.ReadAsync(new byte[1], token) > 0;
        }, cancelamento);

    private async Task<T> RequisitarAsync<T>(Uri url, Func<HttpContent, CancellationToken, Task<T>> ler,
        CancellationToken cancelamento, bool descoberta = false)
    {
        if (!url.IsAbsoluteUri || url.Scheme is not ("http" or "https") ||
            !(WebManParser.NoEscopo(new Uri(url, "/dev_hdd0/"), url) ||
              WebManParser.NoEscopo(new Uri(url, PersonalizacaoXmb.Flash), url)))
            throw new InvalidDataException("Requisição fora da área de arquivos do PS3.");

        int tentativas = descoberta ? 1 : 2;
        bool listagem = url.AbsolutePath.EndsWith('/');
        if (_ritmo.ConfirmandoConexao && (descoberta || !listagem))
            _ritmo.Recuar();
        // O webMAN pode esgotar conexões mesmo com pedidos sequenciais de arquivos pequenos.
        if (!descoberta && _respondeu)
        {
            var espera = listagem
                ? _ritmo.EsperaRestante(Stopwatch.GetElapsedTime(_fimUltimaResposta))
                : TimeSpan.FromMilliseconds(_intervaloMs);
            await AguardarAsync(espera, cancelamento);
        }

        for (int tentativa = 1; ; tentativa++)
        {
            using var limite = CancellationTokenSource.CreateLinkedTokenSource(cancelamento);
            // Na descoberta, não espera o timeout completo em cada endereço sem resposta.
            limite.CancelAfter(descoberta ? TimeSpan.FromMilliseconds(350) : timeout);
            try
            {
                var inicio = Stopwatch.GetTimestamp();
                using var resposta = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limite.Token);
                // Mesmo uma pasta ausente consumiu uma conexão no webMAN.
                _respondeu = true;
                if (resposta.StatusCode != HttpStatusCode.OK)
                {
                    if (!descoberta)
                        _ritmo.DesativarAceleracao();
                    throw new HttpRequestException($"HTTP {(int)resposta.StatusCode} ({resposta.ReasonPhrase})",
                        null, resposta.StatusCode);
                }

                if (descoberta)
                    limite.CancelAfter(timeout);

                // O cliente pede o conteúdo completo, sem compressão. Não publique
                // um fragmento ou um corpo ainda codificado mesmo com status 200.
                var cabecalhos = resposta.Content.Headers;
                if (cabecalhos.Contains("Content-Range") ||
                    cabecalhos.ContentEncoding.Any(c => !c.Equals("identity", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("O webMAN retornou conteúdo parcial ou com codificação inesperada.");

                var resultado = await ler(resposta.Content, limite.Token);
                if (listagem)
                {
                    var duracao = Stopwatch.GetElapsedTime(inicio);
                    Listagens++;
                    _tempoListagens += duracao;
                    if (duracao > _maisLenta)
                        _maisLenta = duracao;
                    if (!descoberta)
                        RegistrarRitmo(url, duracao, tentativa);
                    if (_detalhar)
                        Console.WriteLine($"[Listagem {Listagens}] Resposta {duracao:c} | Pausa {_ritmo.EsperaRestante(TimeSpan.Zero):c}");
                }
                _conectado = true;
                _falhasConsecutivas = 0;
                return resultado;
            }
            catch (Exception ex) when (!cancelamento.IsCancellationRequested && Transitoria(ex))
            {
                bool servidorOcupado = ex is HttpRequestException { StatusCode: not null };
                if (!descoberta && (_conectado || servidorOcupado))
                    _ritmo.Recuar();
                var motivo = ex is OperationCanceledException
                    ? $"Tempo limite de {timeout.TotalSeconds} s excedido."
                    : ex.Message;
                bool queda = _conectado && !descoberta && ex is HttpIOException
                    or HttpRequestException { StatusCode: null } or IOException { InnerException: SocketException }
                    or OperationCanceledException;
                bool sobrecarga = _conectado && !descoberta && ex is HttpRequestException
                    { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable };
                if (tentativa == tentativas)
                {
                    if ((queda || sobrecarga) && ++_falhasConsecutivas >= 2)
                        throw new ConexaoInterrompidaException(url, ex);
                    if (ex is OperationCanceledException)
                        throw new TimeoutException(motivo, ex);
                    throw;
                }

                // Após queda de uma conexão ativa, deixa o servidor recuperar os recursos
                // e reduz o ritmo pelo restante do backup. Não atrasa a descoberta inicial.
                var pausa = (listagem && _conectado) || servidorOcupado
                    ? _ritmo.EsperaRestante(TimeSpan.Zero)
                    : TimeSpan.FromMilliseconds(500);
                if (queda)
                {
                    pausa = TimeSpan.FromSeconds(35);
                    _intervaloMs = Math.Min(800, _intervaloMs * 2);
                }
                _retentativas++;
                Console.WriteLine($"[AVISO] {url.AbsolutePath} | {motivo} Nova tentativa em {pausa.TotalSeconds} s.");
                await AguardarAsync(pausa, cancelamento);
            }
            finally
            {
                _fimUltimaResposta = Stopwatch.GetTimestamp();
            }
        }
    }

    private void RegistrarRitmo(Uri url, TimeSpan duracao, int tentativa)
    {
        // O finally de cada tentativa, inclusive falhas, marca o fim da resposta.
        bool primeira = _fimUltimaResposta == 0 && tentativa == 1;
        bool confirmando = _ritmo.ConfirmandoConexao;
        _ritmo.RegistrarResposta(duracao, primeira);
        var pausa = _ritmo.EsperaRestante(TimeSpan.Zero);
        if (duracao >= TimeSpan.FromMilliseconds(500))
            Console.WriteLine($"[HTTP] [LENTIDÃO] {url.AbsolutePath} | {duracao.TotalMilliseconds:F0} ms. " +
                              $"Pausa prevista entre listagens de {pausa.TotalSeconds:0.###} s.");
        if (confirmando || _ritmo.ConfirmandoConexao)
        {
            var situacao = _ritmo.ConfirmandoConexao ?
                $"Confirmando estabilidade após a conexão inicial. Leituras restantes: {_ritmo.ConfirmacoesRestantes}." :
                pausa >= TimeSpan.FromSeconds(3) ? "Lentidão recorrente. Mantendo a pausa de segurança." :
                "Conexão estável. Retomando gradualmente.";
            Console.WriteLine($"[HTTP] {url.AbsolutePath} | {duracao.TotalMilliseconds:F0} ms | {situacao}");
        }
    }

    private static bool Transitoria(Exception ex) => ex switch
    {
        HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded } => false,
        HttpRequestException erro => erro.StatusCode is null or HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError,
        // Uma falha de gravação local não se resolve baixando o mesmo arquivo outra vez.
        HttpIOException or EndOfStreamException or IOException { InnerException: SocketException }
            or OperationCanceledException => true,
        _ => false
    };

    private static async Task<long> GravarAsync(HttpContent conteudo, string caminho, ItemWebMan item, CancellationToken token)
    {
        var tamanho = item.Tamanho;
        if (string.Equals(conteudo.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase)
            && Path.GetExtension(caminho).ToLowerInvariant() is not (".htm" or ".html"))
            throw new InvalidDataException("O webMAN retornou uma página HTML em vez do arquivo solicitado.");
        if (tamanho.HasValue && conteudo.Headers.ContentLength is long anunciado && anunciado != tamanho)
            throw new InvalidDataException($"O tamanho anunciado ({anunciado}) difere da listagem ({tamanho}).");

        // O temporário fica no mesmo volume para que a troca do arquivo seja uma única operação.
        var temporario = Path.Combine(Path.GetDirectoryName(caminho)!, $"{Guid.NewGuid():N}.tmp");
        await using var origem = await conteudo.ReadAsStreamAsync(token);
        var destino = new FileStream(temporario, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            81920, FileOptions.Asynchronous);
        try
        {
            long bytes;
            await using (destino)
            {
                await origem.CopyToAsync(destino, token);
                bytes = destino.Length;
                if (conteudo.Headers.ContentLength is long esperado && bytes != esperado)
                    throw new EndOfStreamException($"Download incompleto ({bytes} de {esperado} bytes).");
                if (tamanho.HasValue && bytes != tamanho)
                    throw new InvalidDataException($"O tamanho baixado ({bytes}) difere da listagem ({tamanho}).");
                if (bytes == 0 && item.Url.AbsolutePath == "/dev_hdd0/tmp/wm_config.bin")
                    throw new InvalidDataException("O webMAN devolveu wm_config.bin vazio. Configuração descartada.");
                if (bytes == 0 && (item.Url.AbsolutePath == PersonalizacaoXmb.Menu ||
                    item.Url.AbsolutePath.StartsWith(PersonalizacaoXmb.Flash, StringComparison.Ordinal) &&
                    caminho.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("O webMAN devolveu um XML da XMB vazio. Cópia descartada.");
                if (bytes == 0 && new FileInfo(caminho) is { Exists: true, Length: > 0 })
                    throw new InvalidDataException("O webMAN devolveu um arquivo vazio. Cópia anterior preservada.");
            }

            token.ThrowIfCancellationRequested();
            File.Move(temporario, caminho, overwrite: true);
            return bytes;
        }
        catch
        {
            File.Delete(temporario);
            throw;
        }
    }
}
