namespace PS3Backup;

// Uma transação por pasta de jogo. Só os arquivos novos ou divergentes vêm do PS3.
internal sealed class AtualizacaoSave(string pasta, string perfil, int limiteQuarentena, TimeProvider relogio) : IDisposable
{
    private readonly List<(ItemWebMan Item, string Local)> _pendentes = [];
    private readonly Dictionary<string, (ItemWebMan Item, string Hash, DateTime Inicio)> _recebidos =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HistoricoSave _historico = new(pasta, perfil);
    private readonly List<(Uri Url, List<ItemWebMan> Itens)> _listagens = [];
    private readonly Dictionary<string, ItemWebMan> _arquivos = new(StringComparer.OrdinalIgnoreCase);
    private string? _temporaria;
    private bool _mudou;

    public string Atual => _historico.Atual;
    public bool TemCopia => _historico.TemCopia;
    public ResultadoSave? Resultado { get; private set; }

    public void RegistrarListagem(Uri url, string local, List<ItemWebMan> itens)
    {
        _listagens.Add((url, itens));
        foreach (var item in itens.Where(i => !i.Pasta))
            _arquivos.TryAdd(Path.Combine(local, item.Nome), item);
    }

    public void Planejar(ItemWebMan item, string local) => _pendentes.Add((item, local));

    private async Task<long> ReceberAsync(ClienteWebMan cliente, ItemWebMan item, string local, CancellationToken token)
    {
        _temporaria ??= Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(pasta)!,
            $".{Guid.NewGuid():N}.tmp")).FullName;
        var relativo = Path.GetRelativePath(Atual, local);
        var destino = Path.Combine(_temporaria, "Dados", relativo);
        Directory.CreateDirectory(Path.GetDirectoryName(destino)!);
        var inicio = relogio.GetUtcNow().UtcDateTime;
        var bytes = await cliente.BaixarArquivoAsync(item, destino, token);
        var hash = await IndiceBackup.CalcularHashAsync(destino, token);
        var anterior = new FileInfo(local);
        if (!_mudou)
            _mudou = !TemCopia || !anterior.Exists || anterior.Length != bytes ||
                     hash != await IndiceBackup.CalcularHashAsync(local, token);
        _recebidos.Add(local, (item, hash, inicio));
        return bytes;
    }

    public async Task ConfirmarAsync(ClienteWebMan cliente, Uri raiz, IndiceBackup indice,
        ResumoBackup resumo, CancellationToken token)
    {
        try
        {
            await ValidarEPublicarAsync(cliente, raiz, indice, resumo, token);
        }
        catch (InvalidDataException ex) when (Resultado == null)
        {
            Resultado = new(SituacaoSave.Rejeitado, $"{ex.Message} Histórico preservado.");
        }
    }

    private async Task ValidarEPublicarAsync(ClienteWebMan cliente, Uri raiz, IndiceBackup indice,
        ResumoBackup resumo, CancellationToken token)
    {
        if (_arquivos.Count == 0 && !TemCopia)
        {
            Resultado = new(SituacaoSave.Vazio, "Nenhum arquivo para copiar.");
            return;
        }
        if (!_arquivos.TryGetValue(Path.Combine(Atual, "PARAM.SFO"), out var sfo))
            throw new InvalidDataException("PARAM.SFO ausente na listagem do save.");
        if (sfo.Tamanho is < 20 or > 1024 * 1024)
            throw new InvalidDataException("A listagem indica um tamanho inválido para PARAM.SFO.");
        if (TemCopia)
            CompletarPasta(Atual, null, token);

        List<string> suspeitas = [];
        if (_pendentes.Count > 0)
        {
            if (await LocalizarQuarentenaAsync(token) is { } isolado)
            {
                Resultado = new(SituacaoSave.JaIsolado, "Mesmos arquivos da cópia isolada. Sem nova transferência.",
                    Path.GetRelativePath(pasta, isolado));
                return;
            }
            Console.WriteLine($"[Save] [ESTABILIDADE] {raiz.AbsolutePath} | Aguardando o fim da gravação.");
            await cliente.AguardarGravacaoAsync(token);
            await ConferirListagensAsync(cliente, raiz, "antes do download", token);
            foreach (var (item, local) in _pendentes)
            {
                Console.WriteLine($"[Save] Baixando {item.Url.AbsolutePath}");
                try
                {
                    var bytes = await ReceberAsync(cliente, item, local, token);
                    resumo.RegistrarDownload(item.Url, bytes);
                    Console.WriteLine($"[Save] [RECEBIDO] {item.Url.AbsolutePath} | {bytes:N0} bytes em validação");
                }
                catch (InvalidDataException ex)
                {
                    throw new InvalidDataException($"{item.Nome} | {ex.Message}", ex);
                }
                catch (Exception ex) when (ex is HttpRequestException or TimeoutException or IOException
                                           or UnauthorizedAccessException)
                {
                    throw new IOException($"Falha em {item.Url.AbsolutePath} | {ex.Message}", ex);
                }
            }
            // Uma nova gravação também pode começar durante um download
            // que devolveu os mesmos bytes da versão local.
            await ConferirListagensAsync(cliente, raiz, "após o download", token);
            if (_mudou)
            {
                var dados = Path.Combine(_temporaria!, "Dados");
                if (TemCopia)
                    CompletarPasta(Atual, dados, token);
                await ConferirCopiaAsync(dados, indice, token);
                Console.WriteLine($"[Save] [VALIDAÇÃO] {raiz.AbsolutePath} | Conferindo estrutura e histórico.");
                suspeitas = ValidadorSave.Verificar(dados, _historico.Versoes, token);
            }
        }

        token.ThrowIfCancellationRequested();
        var origem = Atual;
        bool guiaRemoto = _arquivos.ContainsKey(Path.Combine(origem, GuiasRestauracao.Nome));
        _historico.MigrarSeNecessario();
        // Uma cópia anterior à rotação pode já ter recebido o guia no formato antigo.
        var guia = Path.Combine(Atual, GuiasRestauracao.Nome);
        if (Atual != pasta && !guiaRemoto && GuiasRestauracao.EhGuiaDeSave(guia))
            File.Move(guia, Path.Combine(pasta, GuiasRestauracao.Nome));
        if (suspeitas.Count > 0)
        {
            await IsolarAsync(origem, suspeitas, token);
            return;
        }
        if (_mudou)
        {
            _historico.Publicar(Path.Combine(_temporaria!, "Dados"));
            Resultado = new(SituacaoSave.Preservado,
                $"{_arquivos.Count} arquivo(s), {_recebidos.Count} recebido(s) e {_arquivos.Count - _recebidos.Count} reutilizado(s).",
                Path.GetFileName(Atual));
        }
        else
        {
            Resultado = new(SituacaoSave.Inalterado, _recebidos.Count == 0
                ? $"{_arquivos.Count} arquivo(s) conferido(s)."
                : $"Conteúdo idêntico após reler {_recebidos.Count} arquivo(s). Sem nova versão.");
        }

        // Usa os hashes conferidos antes de publicar, sem reler o histórico.
        foreach (var (item, hash, inicio) in _recebidos.Values)
            indice.Registrar(item, hash, inicio);
        token.ThrowIfCancellationRequested();
        _historico.AplicarLimite();
    }

    private async Task ConferirCopiaAsync(string dados, IndiceBackup indice, CancellationToken token)
    {
        // A montagem precisa conter exatamente os componentes listados. Compare os
        // recebidos com o download e os reaproveitados com o índice da versão anterior.
        var pendentes = new HashSet<string>(_arquivos.Keys, StringComparer.OrdinalIgnoreCase);
        var pastas = new Stack<string>();
        pastas.Push(dados);
        while (pastas.TryPop(out var pastaAtual))
        {
            HistoricoSave.ExigirPastaNormal(pastaAtual);
            foreach (var entrada in new DirectoryInfo(pastaAtual).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                var relativo = Path.GetRelativePath(dados, entrada.FullName);
                if (entrada.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException($"Link inesperado na cópia do save: {relativo}.");
                if (entrada is DirectoryInfo)
                {
                    pastas.Push(entrada.FullName);
                    continue;
                }

                var local = Path.Combine(Atual, relativo);
                if (!pendentes.Remove(local))
                    throw new InvalidDataException($"Componente inesperado na cópia do save: {relativo}.");
                var item = _arquivos[local];
                if (_recebidos.TryGetValue(local, out var recebido))
                {
                    if (await IndiceBackup.CalcularHashAsync(entrada.FullName, token) != recebido.Hash)
                        throw new InvalidDataException($"O componente recebido {relativo} mudou durante a cópia.");
                    continue;
                }

                if (!await indice.ConteudoConfereAsync(item, entrada.FullName, token))
                    throw new InvalidDataException($"O componente local {relativo} mudou durante a cópia.");
                Console.WriteLine($"[Save] [REUTILIZADO] {item.Url.AbsolutePath} | Cópia local conferida.");
            }
        }
        if (pendentes.Count > 0)
            throw new InvalidDataException($"Componente ausente na cópia: {Path.GetRelativePath(Atual, pendentes.First())}.");
    }

    private async Task ConferirListagensAsync(ClienteWebMan cliente, Uri raiz, string momento, CancellationToken token)
    {
        foreach (var (url, itens) in _listagens)
        {
            var html = await cliente.LerPastaAsync(url, token);
            var depois = WebManParser.Listar(html, url, url).ToList();
            if (!ConferenciaBackup.MesmaListagem(itens, depois))
            {
                ConferenciaBackup.RegistrarDiferencas(itens, depois, $"Save | {momento}");
                var subpasta = url == raiz ? "" : $" Subpasta {url.AbsolutePath}.";
                throw new InvalidDataException($"O jogo ainda está gravando. A pasta mudou {momento}.{subpasta} " +
                    "Nova tentativa no próximo ciclo.");
            }
            Console.WriteLine($"[Save] [ESTÁVEL] {url.AbsolutePath} | {momento}");
        }
    }

    // O índice da quarentena é independente do índice das versões aprovadas.
    private async Task<string?> LocalizarQuarentenaAsync(CancellationToken token)
    {
        try
        {
            var quarentena = _historico.AbrirQuarentena(limiteQuarentena);
            if (!quarentena.TemCopia)
                return null;
            var indice = new IndiceBackup(quarentena.Atual);
            if (indice.Quantidade != _arquivos.Count)
                return null;
            foreach (var (local, item) in _arquivos)
            {
                var isolado = Path.Combine(quarentena.Atual, "Dados", Path.GetRelativePath(Atual, local));
                if (!await indice.EstaAtualizadoAsync(item, isolado, token))
                    return null;
            }
            return quarentena.Atual;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[AVISO] Não foi possível consultar a quarentena de {pasta}. {ex.Message}");
            return null;
        }
    }

    private async Task IsolarAsync(string origem, List<string> motivos, CancellationToken token)
    {
        var quarentena = _historico.AbrirQuarentena(limiteQuarentena);
        // Sem datas confiáveis, a leitura é necessária. Não rotacione duas vezes os mesmos bytes.
        if (quarentena.TemCopia && await MesmoSaveAsync(origem, quarentena.Atual, token))
        {
            await RegistrarQuarentenaAsync(origem, quarentena.Atual, token);
            Resultado = new(SituacaoSave.JaIsolado, "Conteúdo já isolado. " + string.Join(" ", motivos),
                Path.GetRelativePath(pasta, quarentena.Atual));
            return;
        }
        await RegistrarQuarentenaAsync(origem, _temporaria!, token);
        var diagnostico = $"""
            PS3Backup | Cópia suspeita em quarentena
            Save     {Path.GetFileName(pasta)}
            Perfil   {perfil}
            Data     {DateTime.Now:yyyy-MM-dd HH:mm:ss}

            {string.Join(Environment.NewLine, motivos)}

            Os arquivos estão em Dados. A rotação das versões aprovadas foi preservada.
            O alerta não comprova corrupção. Prefira uma versão que o jogo já carregou.
            Consulte COMO RESTAURAR.txt na pasta do jogo. Não envie este relatório ao PS3.
            """;
        File.WriteAllText(Path.Combine(_temporaria!, "DIAGNOSTICO.txt"), diagnostico);
        token.ThrowIfCancellationRequested();
        quarentena.Publicar(_temporaria!);
        _temporaria = null;
        Resultado = new(SituacaoSave.Quarentena, string.Join(" ", motivos) + " Histórico preservado.",
            Path.GetRelativePath(pasta, quarentena.Atual));
        quarentena.AplicarLimite();
    }

    private async Task RegistrarQuarentenaAsync(string origem, string destino, CancellationToken token)
    {
        var indice = new IndiceBackup(destino);
        var inicio = _recebidos.Values.First().Inicio;
        foreach (var (local, item) in _arquivos)
        {
            if (_recebidos.TryGetValue(local, out var recebido))
            {
                indice.Registrar(item, recebido.Hash, recebido.Inicio);
                continue;
            }
            var relativo = Path.GetRelativePath(origem, local);
            await indice.RegistrarAsync(item, Path.Combine(destino, "Dados", relativo), inicio, token);
        }
        indice.Salvar();
    }

    private async Task<bool> MesmoSaveAsync(string origem, string isolado, CancellationToken token)
    {
        var dados = Path.Combine(isolado, "Dados");
        if (!Directory.Exists(dados))
            return false;
        var opcoes = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        if (Directory.EnumerateFiles(dados, "*", opcoes).Count() != _arquivos.Count)
            return false;
        foreach (var local in _arquivos.Keys)
        {
            var relativo = Path.GetRelativePath(origem, local);
            var anterior = Path.Combine(dados, relativo);
            if (!File.Exists(anterior))
                return false;
            var hash = _recebidos.TryGetValue(local, out var recebido)
                ? recebido.Hash : await IndiceBackup.CalcularHashAsync(Path.Combine(_temporaria!, "Dados", relativo), token);
            if (await IndiceBackup.CalcularHashAsync(anterior, token) != hash)
                return false;
        }
        return true;
    }

    // Sem destino, só confere se algum componente desapareceu da listagem.
    private void CompletarPasta(string origem, string? destino, CancellationToken token)
    {
        if (destino != null)
            HistoricoSave.ExigirPastaNormal(destino);
        foreach (var entrada in new DirectoryInfo(origem).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if (entrada.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException($"Link local inesperado em {entrada.FullName}.");

            var caminho = destino == null ? null : Path.Combine(destino, entrada.Name);
            if (entrada is DirectoryInfo subpasta)
            {
                if (caminho != null)
                    Directory.CreateDirectory(caminho);
                CompletarPasta(subpasta.FullName, caminho, token);
            }
            else if (!_arquivos.TryGetValue(entrada.FullName, out var item))
            {
                if (origem == Atual && GuiasRestauracao.EhGuiaDeSave(entrada.FullName))
                    continue;
                throw new InvalidDataException($"Arquivo ausente na listagem do PS3: {entrada.Name}. " +
                    "As versões anteriores foram preservadas.");
            }
            else if (item.Tamanho == 0 && entrada is FileInfo { Length: > 0 })
                throw new InvalidDataException($"O arquivo {entrada.Name} ficou vazio.");
            else if (caminho != null && !_recebidos.ContainsKey(entrada.FullName))
                File.Copy(entrada.FullName, caminho);
        }
    }

    public void Dispose()
    {
        if (_temporaria != null && Directory.Exists(_temporaria))
            Directory.Delete(_temporaria, recursive: true);
    }
}
