using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PS3Backup;

// A pasta com o título existe só no PC. A identidade da coleção no PS3 é o NPWR.
internal sealed class OrganizadorTrofeus(string raiz, string perfil)
{
    private readonly Dictionary<string, string> _locais = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _conflitos = new(StringComparer.OrdinalIgnoreCase);

    public static bool EhColecao(string id) =>
        Regex.IsMatch(id, @"^NPWR[0-9]{5}_[0-9]{2}$", RegexOptions.IgnoreCase);

    private static bool Reservado(string nome) => EhColecao(nome) ||
        nome.Equals("_TROPSYS_", StringComparison.OrdinalIgnoreCase) ||
        nome.Equals(GuiasRestauracao.Nome, StringComparison.OrdinalIgnoreCase) ||
        nome.Length == 8 && nome.All(char.IsAsciiDigit);

    public void OrganizarExistentes(ResumoBackup resumo, CancellationToken token)
    {
        if (!Directory.Exists(raiz))
            return;

        HistoricoSave.ExigirPastaNormal(raiz);
        _locais.Clear();
        _conflitos.Clear();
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
                resumo.RegistrarFalha("Trophy", $"{id} | {ex.Message}");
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
                    Directory.EnumerateFileSystemEntries(pai).SequenceEqual([caminho], StringComparer.OrdinalIgnoreCase))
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

        if (Path.GetFileName(pai) != alternativa)
            GuiasRestauracao.Gravar(pai, GuiasRestauracao.JogoTrofeus(perfil));
    }

    private static string? LerTitulo(string caminho, string id)
    {
        if (!File.Exists(caminho))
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
