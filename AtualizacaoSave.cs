using System.Security.Cryptography;

namespace PS3Backup;

// Uma transação por pasta de jogo. Só os arquivos novos ou divergentes vêm do PS3.
internal sealed class AtualizacaoSave(string pasta, string perfil) : IDisposable
{
    private readonly List<(ItemWebMan Item, string Local, DateTime Inicio)> _recebidos = [];
    private readonly HistoricoSave _historico = new(pasta, perfil);
    private readonly List<(Uri Url, List<ItemWebMan> Itens)> _listagens = [];
    private readonly HashSet<string> _arquivos = new(StringComparer.OrdinalIgnoreCase);
    private string? _temporaria;
    private bool _mudou;

    public string Atual => _historico.Atual;

    public void RegistrarListagem(Uri url, string local, List<ItemWebMan> itens)
    {
        _listagens.Add((url, itens));
        foreach (var item in itens.Where(i => !i.Pasta))
            _arquivos.Add(Path.Combine(local, item.Nome));
    }

    public async Task<long> ReceberAsync(ClienteWebMan cliente, ItemWebMan item, string local, CancellationToken token)
    {
        _temporaria ??= Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(pasta)!,
            $".{Guid.NewGuid():N}.tmp")).FullName;
        var relativo = Path.GetRelativePath(Atual, local);
        var destino = Path.Combine(_temporaria, relativo);
        Directory.CreateDirectory(Path.GetDirectoryName(destino)!);
        var inicio = DateTime.UtcNow;
        var bytes = await cliente.BaixarArquivoAsync(item, destino, token);
        var anterior = new FileInfo(local);
        if (bytes == 0 && anterior.Exists && anterior.Length != 0)
            throw new InvalidDataException($"O arquivo {item.Nome} ficou vazio. Save anterior preservado.");

        if (!_mudou)
            _mudou = !anterior.Exists || anterior.Length != bytes || !await MesmoConteudoAsync(local, destino, token);
        _recebidos.Add((item, relativo, inicio));
        return bytes;
    }

    public async Task ConfirmarAsync(ClienteWebMan cliente, Uri raiz, IndiceBackup indice,
        ResumoBackup resumo, CancellationToken token)
    {
        if (_mudou && Directory.Exists(Atual))
        {
            // Só repete a listagem do save que mudou, respeitando as pausas do cliente.
            foreach (var (url, itens) in _listagens)
            {
                var html = await cliente.LerPastaAsync(url, token);
                var depois = WebManParser.Listar(html, url, raiz);
                if (!itens.OrderBy(i => i.Url.AbsoluteUri).SequenceEqual(depois.OrderBy(i => i.Url.AbsoluteUri)))
                    throw new InvalidDataException($"O save mudou durante a cópia de {url.AbsolutePath}. " +
                        "Aguardando a próxima verificação.");
            }
            CompletarPasta(Atual, _temporaria!, token);
        }

        token.ThrowIfCancellationRequested();
        _historico.MigrarSeNecessario();
        // Uma cópia anterior à rotação pode já ter recebido o guia no formato antigo.
        var guia = Path.Combine(Atual, GuiasRestauracao.Nome);
        if (Atual != pasta && !_arquivos.Contains(guia) && GuiasRestauracao.EhGuiaDeSave(guia))
            File.Move(guia, Path.Combine(pasta, GuiasRestauracao.Nome));
        if (_mudou)
        {
            _historico.Publicar(_temporaria!);
            _temporaria = null;
            resumo.RegistrarVersao();
        }

        foreach (var (item, relativo, inicio) in _recebidos)
            await indice.RegistrarAsync(item, Path.Combine(Atual, relativo), inicio, token);
        token.ThrowIfCancellationRequested();
        _historico.AplicarLimite();
    }

    // Evita combinar uma gravação parcial com componentes de outra versão.
    private void CompletarPasta(string origem, string destino, CancellationToken token)
    {
        foreach (var entrada in new DirectoryInfo(origem).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if (entrada.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException($"Link local inesperado em {entrada.FullName}.");

            var caminho = Path.Combine(destino, entrada.Name);
            if (entrada is DirectoryInfo subpasta)
            {
                Directory.CreateDirectory(caminho);
                CompletarPasta(subpasta.FullName, caminho, token);
            }
            else if (!_arquivos.Contains(entrada.FullName))
            {
                if (origem == Atual && GuiasRestauracao.EhGuiaDeSave(entrada.FullName))
                    continue;
                throw new InvalidDataException($"Arquivo ausente na listagem do PS3: {entrada.Name}. " +
                    "As versões anteriores foram preservadas.");
            }
            else if (!File.Exists(caminho))
                File.Copy(entrada.FullName, caminho);
        }
    }

    private static async Task<bool> MesmoConteudoAsync(string caminho, string novo, CancellationToken token)
    {
        await using var original = File.OpenRead(caminho);
        await using var recebido = File.OpenRead(novo);
        var hash = await SHA256.HashDataAsync(original, token);
        var hashNovo = await SHA256.HashDataAsync(recebido, token);
        return hash.SequenceEqual(hashNovo);
    }

    public void Dispose()
    {
        if (_temporaria != null)
            Directory.Delete(_temporaria, recursive: true);
    }
}
