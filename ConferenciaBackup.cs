namespace PS3Backup;

// Guarda só os metadados da primeira passagem. Cada perfil e categoria tem
// sua própria raiz, mesmo que dois usuários tenham o mesmo identificador de jogo.
internal sealed class ConferenciaBackup
{
    private readonly Dictionary<Uri, List<(Uri Url, List<ItemWebMan> Itens)>> _pastas = [];
    private readonly Dictionary<Uri, List<ItemWebMan>> _recentes = [];
    private readonly HashSet<Uri> _falhas = [];

    public void Limpar()
    {
        _pastas.Clear();
        _recentes.Clear();
        _falhas.Clear();
    }

    public void Registrar(Uri escopo, Uri url, List<ItemWebMan> itens)
    {
        if (!_pastas.TryGetValue(escopo, out var pastas))
            _pastas.Add(escopo, pastas = []);
        pastas.Add((url, itens));
    }

    public void Ignorar(Uri url) => _falhas.Add(url);

    public List<ItemWebMan>? Reutilizar(Uri url) => _recentes.Remove(url, out var itens) ? itens : null;

    public static bool MesmaListagem(List<ItemWebMan> antes, IEnumerable<ItemWebMan> depois) =>
        antes.OrderBy(i => i.Url.AbsoluteUri, StringComparer.Ordinal)
            .SequenceEqual(depois.OrderBy(i => i.Url.AbsoluteUri, StringComparer.Ordinal));

    public async Task<List<ItemWebMan>> SelecionarAsync(Uri raiz, IndiceBackup indice,
        Func<Uri, Uri, Task<List<ItemWebMan>?>> ler, CancellationToken token)
    {
        _recentes.Clear();
        if (_falhas.Contains(raiz) || !_pastas.TryGetValue(raiz, out var inicial))
            return [];

        var atuais = await ler(raiz, raiz);
        if (atuais == null)
            return [];

        foreach (var removido in inicial[0].Itens.ExceptBy(atuais.Select(i => i.Url), i => i.Url))
            Console.WriteLine($"[Conferência] {removido.Url.AbsolutePath} saiu da listagem. Cópia local preservada.");

        var anteriores = inicial[0].Itens.ToLookup(i => i.Nome, StringComparer.OrdinalIgnoreCase);
        var alteracoes = new List<ItemWebMan>();
        // Inclui o grupo inteiro se surgir uma colisão. O serviço bloqueia
        // todos os candidatos antes de gravar qualquer um deles no Windows.
        foreach (var grupo in atuais.Distinct().GroupBy(i => i.Nome, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var item = grupo.First();
            var antes = anteriores[grupo.Key].Distinct().ToList();
            if (!MesmaListagem(antes, grupo) || indice.PrecisaReler(item))
            {
                Console.WriteLine($"[Conferência] {(antes.Count == 0 ? "Novo item" : "Rever item")}: {item.Url.AbsolutePath}");
                alteracoes.AddRange(grupo);
                continue;
            }

            if (!item.Pasta || _falhas.Contains(item.Url) || antes.Count != 1 ||
                !_pastas.TryGetValue(item.Url, out var pastas))
                continue;

            // A data do diretório pode não mudar quando o jogo grava um arquivo.
            // A primeira diferença já justifica reprocessar todo o save pelo fluxo
            // normal. A ordem pai-filho evita consultar uma subpasta que sumiu.
            foreach (var (url, itens) in pastas)
            {
                token.ThrowIfCancellationRequested();
                var depois = await ler(item.Url, url);
                if (depois == null)
                    break;
                if (MesmaListagem(itens, depois) && !depois.Any(indice.PrecisaReler))
                {
                    _recentes[url] = itens;
                    continue;
                }
                Console.WriteLine($"[Conferência] Mudança ou horário ambíguo em {url.AbsolutePath}");
                _recentes[url] = depois;
                alteracoes.Add(item);
                break;
            }
        }
        return alteracoes;
    }
}
