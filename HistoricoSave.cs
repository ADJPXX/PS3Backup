using System.Globalization;
using System.Text.Json;

namespace PS3Backup;

// Só as pastas registradas para este perfil e jogo participam da rotação.
internal sealed class HistoricoSave
{
    internal const string Quarentena = "Quarentena";
    internal const string Protegido = "Protegido";
    private const string Formato = "yyyy-MM-dd_HH-mm-ss-fff";
    private const string Controle = ".versoes.json";
    internal const string SufixoMigracao = ".migracao-ps3backup";
    private sealed record Registro(string Perfil, string Jogo, List<string> Pastas, string? Grupo = null);

    private readonly string _pasta;
    private readonly string _perfil;
    private readonly string _jogo;
    private readonly string? _grupo;
    private readonly int _limite;
    private readonly List<string> _versoes;
    private readonly bool _legado;
    public string Atual => _versoes.Count == 0 ? _pasta : Path.Combine(_pasta, _versoes[^1]);
    public bool TemCopia => _legado || _versoes.Count > 0;
    public IEnumerable<string> Versoes => _legado && _versoes.Count == 0
        ? [_pasta] : _versoes.Select(nome => Path.Combine(_pasta, nome));

    public HistoricoSave AbrirQuarentena(int limite) => new(_pasta, _perfil, Quarentena, limite);
    public HistoricoSave AbrirProtegido() => new(_pasta, _perfil, Protegido, 1);

    public HistoricoSave(string pasta, string perfil) : this(pasta, perfil, null, 3) { }

    private HistoricoSave(string jogo, string perfil, string? grupo, int limite)
    {
        var pasta = grupo == null ? jogo : Path.Combine(jogo, grupo);
        _pasta = pasta;
        _perfil = perfil;
        _grupo = grupo;
        _jogo = Path.GetFileName(jogo);
        _limite = limite;
        var migracao = pasta + SufixoMigracao;
        // Recupera uma eventual interrupção entre as duas renomeações da migração.
        if (grupo == null && !Directory.Exists(pasta) && Directory.Exists(migracao))
        {
            ExigirPastaNormal(migracao);
            var pendentes = Ler(migracao);
            if (pendentes.Count != 1 || !Directory.Exists(Path.Combine(migracao, pendentes[0])))
                throw new InvalidDataException($"Migração incompleta em {migracao}.");
            Directory.Move(migracao, pasta);
        }

        _versoes = [];
        if (!Directory.Exists(pasta))
            return;

        ExigirPastaNormal(pasta);
        if (File.Exists(Path.Combine(pasta, Controle)))
        {
            _versoes = Ler(pasta);
            // Uma interrupção após excluir a quarta pasta pode deixar a lista antiga.
            if (_versoes.Count > _limite && !Directory.Exists(Path.Combine(pasta, _versoes[0])))
            {
                foreach (var restante in _versoes.Skip(1))
                    ExigirPastaNormal(Path.Combine(pasta, restante));
                _versoes.RemoveAt(0);
                Gravar(pasta, _versoes);
            }
            foreach (var versao in _versoes)
                ExigirPastaNormal(Path.Combine(pasta, versao));
            return;
        }

        if (Directory.EnumerateDirectories(pasta).Any(d => NomeValido(Path.GetFileName(d))))
            throw new InvalidDataException($"Histórico sem {Controle} em {pasta}. Cópias preservadas.");
        if (grupo != null)
        {
            if (Directory.EnumerateFileSystemEntries(pasta).Any())
                throw new InvalidDataException($"Pasta sem controle do PS3Backup em {pasta}. Conteúdo preservado.");
            return;
        }

        // A primeira versão de um jogo pode ter ido direto para a quarentena.
        _legado = Directory.EnumerateFileSystemEntries(pasta).Any(c =>
            Path.GetFileName(c) is not (Quarentena or Protegido) && !GuiasRestauracao.EhGuiaDeSave(c));
        if (_legado && (Directory.Exists(Path.Combine(pasta, Quarentena)) ||
                        Directory.Exists(Path.Combine(pasta, Protegido))))
            throw new InvalidDataException($"Não foi possível identificar o histórico em {pasta}. Cópias preservadas.");
    }

    private static bool NomeValido(string nome) =>
        DateTime.TryParseExact(nome, Formato, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    internal static void ExigirPastaNormal(string caminho)
    {
        var atributos = File.GetAttributes(caminho);
        if (!atributos.HasFlag(FileAttributes.Directory) || atributos.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException($"Pasta inválida ou link local em {caminho}.");
    }

    private List<string> Ler(string pasta)
    {
        var arquivo = Path.Combine(pasta, Controle);
        try
        {
            var registro = JsonSerializer.Deserialize<Registro>(File.ReadAllText(arquivo));
            if (registro == null || registro.Perfil != _perfil || registro.Jogo != _jogo || registro.Grupo != _grupo
                || registro.Pastas is not { Count: > 0 } pastas || pastas.Any(nome => !NomeValido(nome))
                || pastas.Distinct().Count() != pastas.Count)
                throw new InvalidDataException($"Histórico inválido ou de outro perfil em {arquivo}.");
            return pastas;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Não foi possível ler o histórico em {arquivo}.", ex);
        }
    }

    private void Gravar(string pasta, List<string> pastas)
    {
        var arquivo = Path.Combine(pasta, Controle);
        var temporario = $"{arquivo}.{Guid.NewGuid():N}.tmp";
        try
        {
            var registro = new Registro(_perfil, _jogo, pastas, _grupo);
            File.WriteAllText(temporario, JsonSerializer.Serialize(registro));
            File.Move(temporario, arquivo, overwrite: true);
        }
        finally
        {
            File.Delete(temporario);
        }
    }

    public void MigrarSeNecessario()
    {
        if (!_legado || _versoes.Count > 0)
            return;

        var migracao = _pasta + SufixoMigracao;
        var data = Directory.GetLastWriteTime(_pasta);
        var guia = Path.Combine(_pasta, GuiasRestauracao.Nome);
        // A inclusão do TXT muda a data da pasta antiga, mas não a dos arquivos do jogo.
        if (GuiasRestauracao.EhGuiaDeSave(guia))
            data = Directory.EnumerateFiles(_pasta)
                .Where(c => !c.Equals(guia, StringComparison.OrdinalIgnoreCase))
                .Select(File.GetLastWriteTime).DefaultIfEmpty(data).Max();
        var nome = data.ToString(Formato, CultureInfo.InvariantCulture);
        if (Directory.Exists(migracao))
        {
            ExigirPastaNormal(migracao);
            // Se o processo parou antes da primeira renomeação, o original continua intacto.
            var arquivos = Directory.GetFileSystemEntries(migracao);
            if (arquivos.Length != 0)
            {
                if (arquivos.Length != 1 || Path.GetFileName(arquivos[0]) != Controle ||
                    Ler(migracao) is not [var pendente])
                    throw new IOException($"Já existe uma migração em {migracao}.");
                nome = pendente;
            }
        }
        var original = Path.Combine(migracao, nome);
        Directory.CreateDirectory(migracao);
        try
        {
            Gravar(migracao, [nome]);
            Directory.Move(_pasta, original);
            Directory.Move(migracao, _pasta);
        }
        catch
        {
            if (Directory.Exists(original) && !Directory.Exists(_pasta))
                Directory.Move(original, _pasta);
            if (!Directory.Exists(original))
            {
                File.Delete(Path.Combine(migracao, Controle));
                Directory.Delete(migracao);
            }
            throw;
        }
        _versoes.Add(nome);
        Console.WriteLine($"[Save] Cópia anterior organizada em {Atual}");
    }

    public void Publicar(string temporaria, string? dataOriginal = null)
    {
        Directory.CreateDirectory(_pasta);
        ExigirPastaNormal(_pasta);
        var data = DateTime.Now;
        var nome = dataOriginal;
        if (nome != null && !NomeValido(nome))
            throw new InvalidDataException("Nome de versão inválido.");
        while (nome == null)
        {
            var candidata = data.ToString(Formato, CultureInfo.InvariantCulture);
            data = data.AddMilliseconds(1);
            if (!Directory.Exists(Path.Combine(_pasta, candidata)))
                nome = candidata;
        }

        var destino = Path.Combine(_pasta, nome);
        Directory.Move(temporaria, destino);
        try
        {
            Gravar(_pasta, [.. _versoes, nome]);
        }
        catch
        {
            Directory.Move(destino, temporaria);
            throw;
        }
        _versoes.Add(nome);
        Console.WriteLine($"[Save] Versão completa em {destino}");
    }

    public void AplicarLimite()
    {
        while (_versoes.Count > _limite)
        {
            var maisAntiga = Path.Combine(_pasta, _versoes[0]);
            ExigirPastaNormal(_pasta);
            foreach (var recente in _versoes.TakeLast(_limite))
                ExigirPastaNormal(Path.Combine(_pasta, recente));
            ExigirPastaNormal(maisAntiga);
            Directory.Delete(maisAntiga, recursive: true);
            _versoes.RemoveAt(0);
            Gravar(_pasta, _versoes);
            Console.WriteLine($"[Save] Removida a versão mais antiga em {maisAntiga}");
        }
    }
}
