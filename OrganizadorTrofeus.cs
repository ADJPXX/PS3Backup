using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PS3Backup;

// A pasta com o título existe só no PC. A identidade da coleção no PS3 é o NPWR.
internal sealed class OrganizadorTrofeus(string raiz, string perfil)
{
    private readonly Dictionary<string, string> _locais = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _conflitos = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _guias = new(StringComparer.OrdinalIgnoreCase);
    private const string Controle = ".perfil.json";
    private sealed record Vinculo(string Perfil);
    private static readonly JsonSerializerOptions OpcoesControle = new() { AllowDuplicateProperties = false };

    private static string LerPerfil(FileInfo arquivo)
    {
        if (arquivo.Length > 1024 || arquivo.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException($"Controle de perfil inválido em {arquivo.FullName}.");
        try
        {
            var perfil = JsonSerializer.Deserialize<Vinculo>(File.ReadAllText(arquivo.FullName), OpcoesControle)?.Perfil;
            if (perfil == null || !NomeDePerfil(perfil))
                throw new InvalidDataException($"Controle de perfil inválido em {arquivo.FullName}.");
            return perfil;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Controle de perfil inválido em {arquivo.FullName}.", ex);
        }
    }

    // Apenas o formato sem subpasta por perfil compartilha o mesmo destino
    // para todos os usuários. Preserva esse vínculo ao alternar os formatos.
    public static void ConferirPerfil(string raiz, string[] perfis, IndiceBackup? indice = null)
    {
        var arquivo = new FileInfo(Path.Combine(raiz, Controle));
        string? anterior;
        if (arquivo.Exists)
        {
            if (perfis.Length > 1)
                return;
            anterior = LerPerfil(arquivo);
        }
        else
        {
            // O guia pode existir mesmo que o console não tenha enviado troféus.
            if (!Directory.EnumerateFileSystemEntries(raiz).Any(c => !NomeDeControle(Path.GetFileName(c))))
                return;
            anterior = GuiasRestauracao.PerfilTrofeusAnterior(raiz);
            if (anterior == null && perfis.Length == 1)
                anterior = (indice ?? new IndiceBackup(Path.GetDirectoryName(raiz)!)).PerfilTrofeus();
            if (anterior == null)
                return;
            VincularPerfil(raiz, anterior);
        }
        if (perfis.Length == 1 && anterior != perfis[0])
            throw new InvalidDataException($"Trophy já pertence ao perfil {anterior}. " +
                "Use a raiz original com esse perfil, configure múltiplos perfis ou escolha outra PastaRaiz.");
    }

    public static void VincularPerfil(string raiz, string perfil)
    {
        var arquivo = Path.Combine(raiz, Controle);
        // A leitura das pastas remotas pode demorar. Confira novamente o vínculo
        // antes de gravar se o controle tiver sido alterado durante a consulta.
        if (File.Exists(arquivo))
        {
            var anterior = LerPerfil(new FileInfo(arquivo));
            if (anterior != perfil)
                throw new InvalidDataException($"Trophy já pertence ao perfil {anterior}. Cópia preservada.");
            return;
        }
        var temporario = $"{arquivo}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporario, JsonSerializer.Serialize(new Vinculo(perfil)));
            File.Move(temporario, arquivo);
        }
        finally
        {
            File.Delete(temporario);
        }
    }

    private static bool NomeDePerfil(string nome) => nome.Length == 8 && nome.All(char.IsAsciiDigit);

    public static bool NomeDeControle(string nome) => NomeDePerfil(nome) ||
        nome.Equals(Controle, StringComparison.OrdinalIgnoreCase) ||
        nome.Equals(GuiasRestauracao.Nome, StringComparison.OrdinalIgnoreCase);

    public static bool EhColecao(string id) =>
        Regex.IsMatch(id, @"^NPWR[0-9]{5}_[0-9]{2}$", RegexOptions.IgnoreCase);

    private static bool Reservado(string nome) => EhColecao(nome) ||
        nome.Equals("_TROPSYS_", StringComparison.OrdinalIgnoreCase) ||
        NomeDeControle(nome);

    public void OrganizarExistentes(ResumoBackup resumo, CancellationToken token)
    {
        if (!Directory.Exists(raiz))
            return;

        HistoricoSave.ExigirPastaNormal(raiz);
        _locais.Clear();
        _conflitos.Clear();
        _guias.Clear();
        foreach (var pasta in new DirectoryInfo(raiz).EnumerateDirectories())
        {
            token.ThrowIfCancellationRequested();
            if (EhColecao(pasta.Name))
                Registrar(pasta);
            else if (!Reservado(pasta.Name) && !pasta.Attributes.HasFlag(FileAttributes.ReparsePoint))
                foreach (var colecao in pasta.EnumerateDirectories("NPWR*").Where(d => EhColecao(d.Name)))
                    Registrar(colecao);
        }

        // Só começa a mover após localizar possíveis duplicatas nos dois formatos.
        foreach (var id in _locais.Keys.ToArray())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                Agrupar(Localizar(id));
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                resumo.RegistrarFalha("Trophy", ex.Message, item: $"{perfil} | {id}");
            }
        }
    }

    private void Registrar(DirectoryInfo pasta)
    {
        if (!_locais.TryAdd(pasta.Name, pasta.FullName) || pasta.Attributes.HasFlag(FileAttributes.ReparsePoint))
            _conflitos.Add(pasta.Name);
    }

    public string Localizar(string id)
    {
        if (!EhColecao(id) || _conflitos.Contains(id))
            throw new InvalidDataException($"Identificador inválido, duplicado ou vinculado em {id}. Cópias preservadas.");
        return _locais.GetValueOrDefault(id) ?? Path.Combine(raiz, id);
    }

    public void Agrupar(string caminho)
    {
        HistoricoSave.ExigirPastaNormal(caminho);
        var id = Path.GetFileName(caminho);
        var pai = Path.GetDirectoryName(caminho)!;
        var alternativa = $"Sem título ({id})";
        if (pai.Equals(raiz, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(pai) == alternativa)
        {
            var sfm = Path.Combine(caminho, "TROPCONF.SFM");
            var sfo = Path.Combine(caminho, "PARAM.SFO");
            if (!File.Exists(sfm) && !File.Exists(sfo) && !File.Exists(Path.Combine(caminho, "TROPUSR.DAT")))
                return;

            var titulo = LerTitulo(sfm, id);
            if (titulo == null && ValidadorSave.LerSfo(sfo, out var nome))
                titulo = NomeJogo.Normalizar(nome);
            if (titulo == null || Reservado(titulo))
                titulo = alternativa;

            var jogo = Path.Combine(raiz, titulo);
            if (!jogo.Equals(pai, StringComparison.OrdinalIgnoreCase))
            {
                var destino = Path.Combine(jogo, id);
                // Se a primeira transferência não trouxe o título, reutiliza a
                // pasta provisória sem arrastar arquivos particulares do usuário.
                if (Path.GetFileName(pai) == alternativa && !Path.Exists(jogo) &&
                    GuiasRestauracao.SomenteDadosEGuia(pai, caminho, GuiasRestauracao.JogoTrofeus(perfil)))
                {
                    Directory.Move(pai, jogo);
                }
                else
                {
                    Directory.CreateDirectory(jogo);
                    HistoricoSave.ExigirPastaNormal(jogo);
                    Directory.Move(caminho, destino);
                }
                _locais[id] = destino;
                Console.WriteLine($"[Trophy] Organizado em {destino}");
                pai = jogo;
            }
        }

        if (!_guias.Contains(pai))
        {
            GuiasRestauracao.Gravar(pai, GuiasRestauracao.JogoTrofeus(perfil));
            _guias.Add(pai);
        }
    }

    private static string? LerTitulo(string caminho, string id)
    {
        if (!File.Exists(caminho) || File.GetAttributes(caminho).HasFlag(FileAttributes.ReparsePoint))
            return null;
        using var arquivo = File.OpenRead(caminho);
        if (arquivo.Length is 0 or > 1024 * 1024)
            return null;
        var bytes = new byte[arquivo.Length];
        arquivo.ReadExactly(bytes);

        // O XML de TROPCONF.SFM pode ter um cabeçalho binário e preenchimento no fim.
        var inicio = bytes.AsSpan().IndexOf("<trophyconf"u8);
        var fim = bytes.AsSpan().LastIndexOf("</trophyconf>"u8);
        if (inicio < 0 || fim < inicio)
            return null;
        try
        {
            using var xml = new MemoryStream(bytes, inicio, fim + "</trophyconf>"u8.Length - inicio, writable: false);
            using var leitor = XmlReader.Create(xml, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            });
            var dados = XElement.Load(leitor);
            var codigo = dados.Element("npcommid")?.Value.Trim();
            if (dados.Name != "trophyconf" || codigo != null && !codigo.Equals(id, StringComparison.OrdinalIgnoreCase))
                return null;

            var titulo = dados.Element("title-name")?.Value.Trim();
            if (titulo == null)
                return null;
            return NomeJogo.Normalizar(Regex.Replace(titulo, @"\s+Trophies$", "", RegexOptions.IgnoreCase));
        }
        catch (XmlException)
        {
            return null;
        }
    }
}
