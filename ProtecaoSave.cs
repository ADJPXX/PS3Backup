namespace PS3Backup;

internal sealed class ProtecaoSave
{
    private readonly HistoricoSave _historico;
    private readonly HistoricoSave _protegido;
    public string Versao { get; }
    public string? Anterior => _protegido.TemCopia ? _protegido.Atual : null;

    public ProtecaoSave(Configuracao config, string selecionada)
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
            Copiar(Versao, temporaria, token);
            var avisos = ValidadorSave.Verificar(temporaria, [], token);
            if (avisos.Count > 0)
                throw new InvalidDataException("A cópia não foi protegida. " + string.Join(" ", avisos));
            token.ThrowIfCancellationRequested();
            _historico.ConferirControle();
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

    private static void Copiar(string origem, string destino, CancellationToken token)
    {
        HistoricoSave.ExigirPastaNormal(origem);
        Directory.CreateDirectory(destino);
        foreach (var item in new DirectoryInfo(origem).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException($"Link local inesperado em {item.FullName}.");
            var caminho = Path.Combine(destino, item.Name);
            if (item is DirectoryInfo)
                Copiar(item.FullName, caminho, token);
            else
            {
                File.Copy(item.FullName, caminho);
                Console.WriteLine($"[Manual] [Save] Arquivo copiado para validação da proteção | {item.FullName}");
            }
        }
    }
}
