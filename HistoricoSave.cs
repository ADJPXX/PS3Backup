using System.Globalization;
using System.Text.Json;

namespace PS3Backup;

// Só as pastas registradas para este perfil e jogo participam da rotação.
internal sealed class HistoricoSave
{
    internal const string Quarentena = "Quarentena";
    internal const string Protegido = "Protegido";
    private const string Formato = "dd_MM_yyyy - HH_mm_ss";
    private const string FormatoAntigo = "yyyy-MM-dd_HH-mm-ss-fff";
    private const string Controle = ".versoes.json";
    private static readonly JsonSerializerOptions Leitura = new() { AllowDuplicateProperties = false };
    internal const string SufixoMigracao = ".migracao-ps3backup";
    private sealed record Registro(string Perfil, string Jogo, List<string> Pastas, string? Grupo = null,
        Dictionary<string, string>? NovasDatas = null, bool Publicando = false);

    private readonly string _pasta;
    private readonly string _perfil;
    private readonly string _jogo;
    private readonly string? _grupo;
    private readonly int _limite;
    private readonly List<string> _versoes;
    private readonly bool _legado;
    private Dictionary<string, string>? _datasPendentes;
    private bool _publicando;
    private string? _controleLido;
    public string Atual => _versoes.Count == 0 ? _pasta : Path.Combine(_pasta, _versoes[^1]);
    public bool TemCopia => _legado || _versoes.Count > 0;
    public IEnumerable<string> Versoes => _legado && _versoes.Count == 0
        ? [_pasta] : _versoes.Select(nome => Path.Combine(_pasta, nome));

    public HistoricoSave AbrirQuarentena(int limite) => new(_pasta, _perfil, Quarentena, limite);
    public HistoricoSave AbrirProtegido() => new(_pasta, _perfil, Protegido, 1);

    public HistoricoSave(string pasta, string perfil) : this(pasta, perfil, null, 3) { }

    private HistoricoSave(string jogo, string perfil, string? grupo, int limite)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limite);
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
            ExigirPastaNormal(Path.Combine(migracao, pendentes[0]));
            Directory.Move(migracao, pasta);
        }

        _versoes = [];
        if (!Directory.Exists(pasta))
            return;

        ExigirPastaNormal(pasta);
        if (Path.Exists(Path.Combine(pasta, Controle)))
        {
            _versoes = Ler(pasta);
            // A publicação só passa a valer depois da renomeação da pasta completa.
            if (_publicando && !Path.Exists(Path.Combine(pasta, _versoes[^1])))
                _versoes.RemoveAt(_versoes.Count - 1);
            var rotacaoPendente = _versoes.Count > _limite && !Path.Exists(Path.Combine(pasta, _versoes[0]));
            if (rotacaoPendente)
                _versoes.RemoveAt(0);
            foreach (var versao in _versoes)
                ExigirPastaNormal(Path.Combine(pasta, versao));
            if (_publicando || rotacaoPendente)
                Gravar(pasta, _versoes);
            return;
        }

        if (Directory.EnumerateDirectories(pasta).Any(d => NomeValido(Path.GetFileName(d))))
            throw new InvalidDataException($"Histórico sem {Controle} em {pasta}. Cópias preservadas.");
        if (grupo != null)
        {
            if (ItensDaPasta(pasta).Any())
                throw new InvalidDataException($"Pasta sem controle do PS3Backup em {pasta}. Conteúdo preservado.");
            return;
        }

        // A primeira versão de um jogo pode ter ido direto para a quarentena.
        _legado = ItensDaPasta(pasta).Any(c =>
            Path.GetFileName(c) is not (Quarentena or Protegido) && !GuiasRestauracao.EhGuiaDeSave(c));
        if (_legado && (Directory.Exists(Path.Combine(pasta, Quarentena)) ||
                        Directory.Exists(Path.Combine(pasta, Protegido))))
            throw new InvalidDataException($"Não foi possível identificar o histórico em {pasta}. Cópias preservadas.");
    }

    // Uma queda antes da primeira troca do JSON pode deixar apenas o temporário.
    // Ignore exclusivamente o formato criado por Gravar, sem apagar arquivos avulsos.
    private static IEnumerable<string> ItensDaPasta(string pasta)
    {
        const string prefixo = Controle + ".";
        foreach (var caminho in Directory.EnumerateFileSystemEntries(pasta))
        {
            var nome = Path.GetFileName(caminho);
            if (nome.Length == prefixo.Length + 32 + 4 && nome.StartsWith(prefixo, StringComparison.Ordinal) &&
                nome.EndsWith(".tmp", StringComparison.Ordinal) &&
                Guid.TryParseExact(nome.AsSpan(prefixo.Length, 32), "N", out _) &&
                (File.GetAttributes(caminho) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0)
                continue;
            yield return caminho;
        }
    }

    private static bool LerData(string nome, string formato, out DateTime data) =>
        DateTime.TryParseExact(nome, formato, CultureInfo.InvariantCulture, DateTimeStyles.None, out data);

    private static bool NomeValido(string nome) =>
        LerData(nome, Formato, out _) || LerData(nome, FormatoAntigo, out _);

    private string NomeDisponivel(DateTime data, HashSet<string>? reservados = null, bool novaVersao = false)
    {
        while (true)
        {
            var nome = data.ToString(Formato, CultureInfo.InvariantCulture);
            if (!Path.Exists(Path.Combine(_pasta, nome)) &&
                (!novaVersao || !Path.Exists(Path.Combine(_pasta, Protegido, nome))) &&
                (reservados == null || reservados.Add(nome)))
                return nome;
            if (data.Year == 9999 && data > DateTime.MaxValue.AddSeconds(-1))
                throw new InvalidDataException($"Não há data disponível para a versão em {_pasta}.");
            data = data.AddSeconds(1);
        }
    }

    internal static void ExigirPastaNormal(string caminho)
    {
        var atributos = File.GetAttributes(caminho);
        if (!atributos.HasFlag(FileAttributes.Directory) || atributos.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException($"Pasta inválida ou link local em {caminho}.");
    }

    private static string LerControle(string arquivo)
    {
        var atributos = File.GetAttributes(arquivo);
        if ((atributos & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException($"Arquivo de controle inválido em {arquivo}.");
        return File.ReadAllText(arquivo);
    }

    private List<string> Ler(string pasta)
    {
        var arquivo = Path.Combine(pasta, Controle);
        try
        {
            _controleLido = LerControle(arquivo);
            var registro = JsonSerializer.Deserialize<Registro>(_controleLido, Leitura);
            if (registro == null || registro.Perfil != _perfil || registro.Jogo != _jogo || registro.Grupo != _grupo
                || registro.Pastas is not { Count: > 0 } pastas || pastas.Any(nome => !NomeValido(nome))
                || pastas.Distinct().Count() != pastas.Count)
                throw new InvalidDataException($"Histórico inválido ou de outro perfil em {arquivo}.");
            if (registro.Publicando && (pasta != _pasta || registro.NovasDatas != null))
                throw new InvalidDataException($"Publicação inválida em {arquivo}.");
            _publicando = registro.Publicando;
            // Uma interrupção pode deixar apenas parte das pastas com o novo nome.
            // Resolve cada caminho sem alterar o disco durante a leitura.
            if (registro.NovasDatas is { Count: > 0 } plano)
            {
                if (pasta != _pasta || plano.Values.Distinct().Count() != plano.Count)
                    throw new InvalidDataException($"Conversão de datas inválida em {arquivo}.");
                foreach (var (antigo, novo) in plano)
                {
                    int indice = pastas.IndexOf(antigo);
                    if (indice < 0 || !LerData(antigo, FormatoAntigo, out _) ||
                        !LerData(novo, Formato, out _) || pastas.Contains(novo))
                        throw new InvalidDataException($"Nome inválido na conversão de datas em {arquivo}.");
                    var origem = Path.Exists(Path.Combine(pasta, antigo));
                    var destino = Path.Exists(Path.Combine(pasta, novo));
                    if (origem == destino)
                        throw new InvalidDataException($"Conversão ambígua em {arquivo}. Cópias preservadas.");
                    if (destino)
                        pastas[indice] = novo;
                }
                _datasPendentes = plano;
            }
            return pastas;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Não foi possível ler o histórico em {arquivo}.", ex);
        }
    }

    // O arquivo pode ter sido restaurado ou editado durante um download ou diálogo.
    internal void ConferirControle()
    {
        ExigirPastaNormal(_pasta);
        var arquivo = Path.Combine(_pasta, Controle);
        var atual = Path.Exists(arquivo) ? LerControle(arquivo) : null;
        if (_controleLido != atual)
            throw new InvalidDataException($"O histórico mudou em {arquivo}. Reabra o save antes de continuar.");
    }

    private void Gravar(string pasta, List<string> pastas, Dictionary<string, string>? novasDatas = null,
        bool publicando = false)
    {
        var arquivo = Path.Combine(pasta, Controle);
        if (pasta == _pasta)
            ConferirControle();
        if (pastas.Count == 0)
        {
            // A primeira publicação foi interrompida antes de mover qualquer arquivo.
            File.Delete(arquivo);
            _controleLido = null;
            return;
        }
        var temporario = $"{arquivo}.{Guid.NewGuid():N}.tmp";
        try
        {
            var registro = new Registro(_perfil, _jogo, pastas, _grupo, novasDatas, publicando);
            var texto = JsonSerializer.Serialize(registro);
            File.WriteAllText(temporario, texto);
            File.Move(temporario, arquivo, overwrite: _controleLido != null);
            _controleLido = texto;
        }
        finally
        {
            File.Delete(temporario);
        }
    }

    public void AtualizarDatas(int limiteQuarentena)
    {
        var plano = PlanejarDatas();
        // Uma versão protegida deve receber o mesmo nome da sua origem, mesmo
        // quando havia duas gravações no mesmo segundo no formato antigo.
        AtualizarGrupo(Protegido, 1, plano);
        ConverterDatas(plano);
        AtualizarGrupo(Quarentena, limiteQuarentena);
    }

    private void AtualizarGrupo(string grupo, int limite, Dictionary<string, string>? originais = null)
    {
        if (!Directory.Exists(Path.Combine(_pasta, grupo)))
            return;
        try
        {
            var historico = new HistoricoSave(_pasta, _perfil, grupo, limite);
            historico.ConverterDatas(historico.PlanejarDatas(originais));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.WriteLine($"[AVISO] Não foi possível atualizar as datas de {grupo} em {_pasta}. {ex.Message}");
        }
    }

    private Dictionary<string, string> PlanejarDatas(Dictionary<string, string>? originais = null)
    {
        // A cópia protegida já pode ter adotado o nome escolhido antes da interrupção.
        // Não recalcule os segundos reservados mesmo que outro nome tenha ficado livre.
        if (_datasPendentes != null)
            return _datasPendentes;
        var plano = new Dictionary<string, string>();
        var reservados = new HashSet<string>();
        foreach (var antigo in _versoes)
        {
            if (!LerData(antigo, FormatoAntigo, out var data))
                continue;
            if (originais != null && originais.TryGetValue(antigo, out var original))
                data = DateTime.ParseExact(original, Formato, CultureInfo.InvariantCulture);
            plano.Add(antigo, NomeDisponivel(data, reservados));
        }
        return plano;
    }

    private void ConverterDatas(Dictionary<string, string> plano)
    {
        if (plano.Count == 0)
            return;

        ExigirPastaNormal(_pasta);
        // O plano original permanece válido enquanto parte das versões já está renomeada.
        if (_datasPendentes == null)
            Gravar(_pasta, _versoes, plano);
        else
            ConferirControle();
        for (int i = 0; i < _versoes.Count; i++)
        {
            if (!plano.TryGetValue(_versoes[i], out var novo))
                continue;
            var origem = Path.Combine(_pasta, _versoes[i]);
            ExigirPastaNormal(origem);
            Directory.Move(origem, Path.Combine(_pasta, novo));
            _versoes[i] = novo;
        }
        Gravar(_pasta, _versoes);
        _datasPendentes = null;
    }

    public void MigrarSeNecessario()
    {
        if (!_legado || _versoes.Count > 0)
            return;

        ConferirControle();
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
            var arquivos = ItensDaPasta(migracao).ToArray();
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
                var arquivo = Path.Combine(migracao, Controle);
                if (_controleLido != null && File.Exists(arquivo) && LerControle(arquivo) == _controleLido)
                    File.Delete(arquivo);
                if (!Directory.EnumerateFileSystemEntries(migracao).Any())
                    Directory.Delete(migracao);
                _controleLido = null;
            }
            throw;
        }
        _versoes.Add(nome);
        Console.WriteLine($"[Save] Cópia anterior organizada em {Atual}");
    }

    public void Publicar(string temporaria, string? dataOriginal = null)
    {
        ExigirPastaNormal(temporaria);
        Directory.CreateDirectory(_pasta);
        ExigirPastaNormal(_pasta);
        var data = DateTime.Now;
        if (dataOriginal != null && !LerData(dataOriginal, Formato, out data) &&
            !LerData(dataOriginal, FormatoAntigo, out data))
            throw new InvalidDataException("Nome de versão inválido.");
        var nome = NomeDisponivel(data, novaVersao: _grupo == null);

        var destino = Path.Combine(_pasta, nome);
        // Sem este registro, uma interrupção após o Move deixaria a primeira
        // versão sem histórico, indistinguível de uma pasta particular.
        Gravar(_pasta, [.. _versoes, nome], publicando: true);
        try
        {
            Directory.Move(temporaria, destino);
        }
        catch
        {
            Gravar(_pasta, _versoes);
            throw;
        }
        _versoes.Add(nome);
        Gravar(_pasta, _versoes);
        Console.WriteLine($"[Save] [PUBLICAÇÃO] {_grupo ?? "Histórico"} | {destino}");
    }

    public void AplicarLimite()
    {
        while (_versoes.Count > _limite)
        {
            var maisAntiga = Path.Combine(_pasta, _versoes[0]);
            ConferirControle();
            foreach (var recente in _versoes.TakeLast(_limite))
                ExigirPastaNormal(Path.Combine(_pasta, recente));
            ExigirPastaNormal(maisAntiga);
            // Uma falha na gravação do controle não pode apagar uma versão.
            var retirada = Path.Combine(_pasta, $".{Guid.NewGuid():N}.tmp");
            Directory.Move(maisAntiga, retirada);
            try
            {
                Gravar(_pasta, [.. _versoes.Skip(1)]);
            }
            catch
            {
                Directory.Move(retirada, maisAntiga);
                throw;
            }
            _versoes.RemoveAt(0);
            Directory.Delete(retirada, recursive: true);
            Console.WriteLine($"[Save] [ROTAÇÃO] {_grupo ?? "Histórico"} | Removida a versão mais antiga em {maisAntiga}");
        }
    }
}
