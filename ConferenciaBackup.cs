using System.Runtime.CompilerServices;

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

    public static bool MesmaListagem(List<ItemWebMan> antes, IEnumerable<ItemWebMan> depois)
    {
        // A ordem costuma ser estável. Evita ordenar e materializar duas cópias
        // de cada pasta quando o webMAN devolve a mesma sequência.
        if (depois.TryGetNonEnumeratedCount(out var quantidade) && quantidade != antes.Count)
            return false;
        var atuais = depois as List<ItemWebMan> ?? depois.ToList();
        if (antes.SequenceEqual(atuais))
            return true;
        return antes.OrderBy(i => i.Url.AbsoluteUri, StringComparer.Ordinal)
            .SequenceEqual(atuais.OrderBy(i => i.Url.AbsoluteUri, StringComparer.Ordinal));
    }

    public static void RegistrarDiferencas(List<ItemWebMan> antes, List<ItemWebMan> depois, string etapa)
    {
        // Só compara os detalhes quando as listagens já divergiram. Não consulta o PS3.
        var originais = antes.ToLookup(i => i.Url);
        foreach (var item in depois.Except(antes))
        {
            var anterior = originais[item.Url].FirstOrDefault();
            if (anterior == null)
                Console.WriteLine($"[{etapa}] [NOVO] {item.Url.AbsolutePath}");
            else
                Console.WriteLine($"[{etapa}] [ALTERADO] {item.Url.AbsolutePath} | " +
                                  $"{Metadados(anterior)} → {Metadados(item)}");
        }
        foreach (var item in antes.ExceptBy(depois.Select(i => i.Url), i => i.Url))
            Console.WriteLine($"[{etapa}] [AUSENTE] {item.Url.AbsolutePath} saiu da listagem.");

        static string Metadados(ItemWebMan item) =>
            $"{item.Tamanho?.ToString("N0") ?? "?"} bytes, {item.Modificado?.ToString("yyyy-MM-dd HH:mm:ss") ?? "data desconhecida"}";
    }

    // Entrega cada grupo assim que houver uma diferença. O consumidor termina
    // a cópia e a validação antes de pedir a próxima listagem ao webMAN.
    public async IAsyncEnumerable<List<ItemWebMan>> SelecionarAsync(Uri raiz, IndiceBackup indice,
        Func<Uri, Uri, Task<List<ItemWebMan>?>> ler, [EnumeratorCancellation] CancellationToken token)
    {
        _recentes.Clear();
        if (_falhas.Contains(raiz) || !_pastas.TryGetValue(raiz, out var inicial))
            yield break;

        var atuais = await ler(raiz, raiz);
        if (atuais == null)
            yield break;

        foreach (var removido in inicial[0].Itens.ExceptBy(atuais.Select(i => i.Url), i => i.Url))
            Console.WriteLine($"[Conferência] {removido.Url.AbsolutePath} saiu da listagem. Cópia local preservada.");

        var anteriores = inicial[0].Itens.ToLookup(i => i.Nome, StringComparer.OrdinalIgnoreCase);
        // Inclui o grupo inteiro se surgir uma colisão. O serviço bloqueia
        // todos os candidatos antes de gravar qualquer um deles no Windows.
        foreach (var grupo in atuais.Distinct().GroupBy(i => i.Nome, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            _recentes.Clear();
            var item = grupo.First();
            var antes = anteriores[grupo.Key].Distinct().ToList();
            if (!MesmaListagem(antes, grupo) || indice.PrecisaReler(item))
            {
                Console.WriteLine($"[Conferência] {(antes.Count == 0 ? "Novo item" : "Rever item")}: {item.Url.AbsolutePath}");
                yield return grupo.ToList();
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
                bool mesma = MesmaListagem(itens, depois);
                if (mesma && !depois.Any(indice.PrecisaReler))
                {
                    Console.WriteLine($"[Conferência] [SEM MUDANÇAS] {url.AbsolutePath} | {itens.Count} item(ns)");
                    _recentes[url] = itens;
                    continue;
                }
                if (mesma)
                {
                    foreach (var arquivo in depois.Where(indice.PrecisaReler))
                        Console.WriteLine($"[Conferência] [HORÁRIO AMBÍGUO] Relendo {arquivo.Url.AbsolutePath}");
                }
                else
                    RegistrarDiferencas(itens, depois, "Conferência");
                _recentes[url] = depois;
                yield return [item];
                break;
            }
        }
        _recentes.Clear();
    }
}
