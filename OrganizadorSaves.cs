using System.Text.RegularExpressions;

namespace PS3Backup;

// O identificador remoto continua sendo a chave do histórico, mesmo quando
// o título muda ou várias pastas de um jogo compartilham o mesmo título.
internal sealed class OrganizadorSaves(string raiz, string perfil, int limiteQuarentena)
{
    private readonly Dictionary<string, string> _locais = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _titulos = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _conflitos = new(StringComparer.OrdinalIgnoreCase);

    private static bool Registrado(string pasta) =>
        File.Exists(Path.Combine(pasta, ".versoes.json")) ||
        File.Exists(Path.Combine(pasta, HistoricoSave.Quarentena, ".versoes.json"));

    private static string? Codigo(string id) =>
        Regex.IsMatch(id, "^[A-Za-z]{4}[0-9]{5}") ? id[..9].ToUpperInvariant() : null;

    private static bool NomeDePerfil(string nome) => nome.Length == 8 && nome.All(char.IsAsciiDigit);

    private static IEnumerable<string> Subpastas(string pasta) =>
        Directory.EnumerateDirectories(pasta, "*", new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        }).Where(c => !c.EndsWith(HistoricoSave.SufixoMigracao, StringComparison.OrdinalIgnoreCase));

    private void Registrar(string local)
    {
        var id = Path.GetFileName(local);
        if (!_locais.TryAdd(id, local))
            _conflitos.Add(id);
        var pai = Path.GetDirectoryName(local)!;
        if (pai != raiz && Codigo(id) is { } codigo && Path.GetFileName(pai) != codigo)
            _titulos.TryAdd(codigo, Path.GetFileName(pai));
    }

    public void OrganizarExistentes(ResumoBackup resumo, CancellationToken token, Uri? endereco = null)
    {
        if (!Directory.Exists(raiz))
            return;
        HistoricoSave.ExigirPastaNormal(raiz);
        _locais.Clear();
        _titulos.Clear();
        _conflitos.Clear();
        // Indexa os dois formatos antes de mover qualquer pasta. Se o mesmo ID
        // existir nos dois, não é seguro escolher qual histórico deve receber o backup.
        foreach (var pasta in Subpastas(raiz))
        {
            token.ThrowIfCancellationRequested();
            if (Registrado(pasta))
                Registrar(pasta);
            else if (!NomeDePerfil(Path.GetFileName(pasta)) && !File.Exists(Path.Combine(pasta, "PARAM.SFO")))
                foreach (var local in Subpastas(pasta).Where(Registrado))
                    Registrar(local);
        }

        foreach (var id in _locais.Keys.ToArray())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var caminho = Localizar(id);
                var historico = new HistoricoSave(caminho, perfil);
                historico.AtualizarDatas(limiteQuarentena);
                // A recuperação da primeira publicação interrompida pode remover
                // o último controle, inclusive se era uma cópia em quarentena.
                if (!Registrado(caminho))
                {
                    _locais.Remove(id);
                    continue;
                }
                var destino = Agrupar(caminho, historico);
                if (endereco != null)
                {
                    GuiasRestauracao.Gravar(Path.GetDirectoryName(destino)!, GuiasRestauracao.Jogo());
                    GuiasRestauracao.Gravar(destino, GuiasRestauracao.SaveLocal(endereco, perfil, destino));
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                _conflitos.Add(id);
                resumo.RegistrarFalha("Organização de saves", ex.Message, item: $"{perfil} | {id}");
            }
        }
    }

    public string Localizar(string id)
    {
        if (_conflitos.Contains(id))
            throw new InvalidDataException($"Histórico duplicado ou indisponível para {id}. Cópias preservadas.");
        if (_locais.TryGetValue(id, out var local))
            return local;
        var caminho = Path.Combine(raiz, id);
        if (Directory.Exists(caminho))
        {
            HistoricoSave.ExigirPastaNormal(caminho);
            if (Subpastas(caminho).Any(Registrado))
                throw new InvalidDataException($"O identificador {id} coincide com uma pasta de jogo.");
        }
        return caminho;
    }

    public string Agrupar(string caminho, HistoricoSave? historico = null)
    {
        var id = Path.GetFileName(caminho);
        var pai = Path.GetDirectoryName(caminho)!;
        var codigo = Codigo(id);
        var alternativa = codigo ?? $"Sem título ({id})";
        if (pai != raiz && Path.GetFileName(pai) != alternativa)
            return caminho;
        if (!Registrado(caminho))
            return caminho;

        historico ??= new HistoricoSave(caminho, perfil);
        var titulo = codigo == null ? null : _titulos.GetValueOrDefault(codigo);
        if (titulo == null)
        {
            var origem = historico.Atual;
            if (!historico.TemCopia)
            {
                var isolado = historico.AbrirQuarentena(limiteQuarentena);
                origem = Path.Combine(isolado.Atual, "Dados");
                HistoricoSave.ExigirPastaNormal(origem);
            }

            var sfo = Path.Combine(origem, "PARAM.SFO");
            if (ValidadorSave.LerSfo(sfo, out var nome))
                titulo = NomeJogo.Normalizar(nome);
            if (codigo != null && titulo != null)
                _titulos.TryAdd(codigo, titulo);
        }

        titulo ??= alternativa;
        if (titulo.Equals(id, StringComparison.OrdinalIgnoreCase) || NomeDePerfil(titulo))
            titulo += " (jogo)";
        var jogo = Path.Combine(raiz, titulo);
        if (jogo.Equals(pai, StringComparison.OrdinalIgnoreCase))
            return caminho;
        var destino = Path.Combine(jogo, id);
        // Ao descobrir o título, reaproveita a pasta provisória com o seu guia,
        // sem levar notas particulares nem outros saves do mesmo código.
        if (pai != raiz && !Path.Exists(jogo) &&
            GuiasRestauracao.SomenteDadosEGuia(pai, caminho, GuiasRestauracao.Jogo()))
        {
            Directory.Move(pai, jogo);
        }
        else
        {
            Directory.CreateDirectory(jogo);
            HistoricoSave.ExigirPastaNormal(jogo);
            if (Registrado(jogo) || File.Exists(Path.Combine(jogo, "PARAM.SFO")))
                throw new InvalidDataException($"Já existe um save em {jogo}. Nenhum histórico foi mesclado.");
            Directory.Move(caminho, destino);
        }
        _locais[id] = destino;
        Console.WriteLine($"[Save] Organizado em {destino}");
        return destino;
    }
}
