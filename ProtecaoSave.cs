namespace PS3Backup;

internal sealed class ProtecaoSave
{
    private readonly HistoricoSave _historico;
    private readonly HistoricoSave _protegido;
    private readonly Dictionary<string, (long Tamanho, DateTime Modificado, string? Hash)> _selecao;
    public string Versao { get; }
    public string? Anterior => _protegido.TemCopia ? _protegido.Atual : null;

    public ProtecaoSave(Configuracao config, string selecionada, CancellationToken token = default)
    {
        var raiz = Path.Combine(config.PastaRaiz, "Save");
        Versao = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selecionada));
        var relativo = Path.GetRelativePath(raiz, Versao);
        var partes = relativo.Split(Path.DirectorySeparatorChar);
        bool varios = config.Perfis.Length > 1;
        int inicio = varios ? 1 : 0;
        if (Path.IsPathRooted(relativo) || partes.Length - inicio is not (2 or 3) ||
            partes.Any(p => p is "." or ".." or "") ||
            (!varios && partes.Length == 3 && partes[0].Length == 8 && partes[0].All(char.IsAsciiDigit)) ||
            (varios && !config.Perfis.Contains(partes[0])))
            throw new InvalidDataException("Escolha uma pasta datada dentro do jogo e do save do perfil configurado.");

        var perfil = varios ? partes[0] : config.Perfis[0];
        var jogo = Path.GetDirectoryName(Versao)!;
        HistoricoSave.ExigirPastaNormal(raiz);
        var ancestral = raiz;
        foreach (var parte in partes[..^1])
        {
            ancestral = Path.Combine(ancestral, parte);
            HistoricoSave.ExigirPastaNormal(ancestral);
        }
        _historico = new HistoricoSave(jogo, perfil);
        if (!_historico.Versoes.Contains(Versao, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Selecione uma das versões datadas do histórico normal do jogo.");

        _protegido = _historico.AbrirProtegido();
        if (_protegido.Versoes.Any(v => Path.GetFileName(v) == Path.GetFileName(Versao)))
            throw new InvalidDataException("Esta versão já está protegida.");

        // O diálogo de confirmação pode ficar aberto enquanto outro programa altera a versão.
        _selecao = Itens(Versao, token).ToDictionary(i => i.FullName,
            i => (i is FileInfo f ? f.Length : -1, i.LastWriteTimeUtc, i is FileInfo ? Hash(i.FullName) : null),
            StringComparer.Ordinal);
    }

    public string Proteger(bool substituir, CancellationToken token)
    {
        if (Anterior != null && !substituir)
            throw new InvalidOperationException("A substituição da versão protegida precisa ser confirmada.");

        token.ThrowIfCancellationRequested();
        _historico.ConferirControle();
        var temporaria = Path.Combine(Path.GetDirectoryName(Versao)!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(temporaria);
            ConferirSelecao(token, temporaria);
            var avisos = ValidadorSave.Verificar(temporaria, [], token);
            if (avisos.Count > 0)
                throw new InvalidDataException("A cópia não foi protegida. " + string.Join(" ", avisos));
            token.ThrowIfCancellationRequested();
            _historico.ConferirControle();
            ConferirSelecao(token);
            token.ThrowIfCancellationRequested();
            _protegido.Publicar(temporaria, Path.GetFileName(Versao));
            // Só o comando manual e confirmado pode remover uma cópia protegida.
            if (substituir)
                _protegido.AplicarLimite();
            return _protegido.Atual;
        }
        finally
        {
            if (Directory.Exists(temporaria))
                Directory.Delete(temporaria, recursive: true);
        }
    }

    private static string Hash(string caminho)
    {
        using var arquivo = File.OpenRead(caminho);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(arquivo));
    }

    private void ConferirSelecao(CancellationToken token, string? copiarPara = null)
    {
        const string mensagem = "A versão selecionada mudou. Selecione novamente o save antes de protegê-lo.";
        int quantidade = 0;
        foreach (var item in Itens(Versao, token))
        {
            if (!_selecao.TryGetValue(item.FullName, out var anterior) ||
                (item is FileInfo f ? f.Length : -1) != anterior.Tamanho || item.LastWriteTimeUtc != anterior.Modificado)
                throw new InvalidDataException(mensagem);
            quantidade++;
            if (copiarPara == null)
                continue;

            var caminho = Path.Combine(copiarPara, Path.GetRelativePath(Versao, item.FullName));
            if (item is DirectoryInfo)
                Directory.CreateDirectory(caminho);
            else
            {
                File.Copy(item.FullName, caminho);
                if (Hash(caminho) != anterior.Hash)
                    throw new InvalidDataException(mensagem);
                Console.WriteLine($"[Manual] [Save] Arquivo copiado para validação da proteção | {item.FullName}");
            }
        }
        if (quantidade != _selecao.Count)
            throw new InvalidDataException(mensagem);
    }

    private static IEnumerable<FileSystemInfo> Itens(string origem, CancellationToken token)
    {
        HistoricoSave.ExigirPastaNormal(origem);
        foreach (var item in new DirectoryInfo(origem).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException($"Link local inesperado em {item.FullName}.");
            yield return item;
            if (item is DirectoryInfo)
                foreach (var filho in Itens(item.FullName, token))
                    yield return filho;
        }
    }
}
