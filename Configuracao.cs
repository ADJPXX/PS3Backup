using System.Text.Json;
using System.Text.Json.Nodes;

namespace PS3Backup;

internal sealed class Configuracao
{
    private static readonly JsonSerializerOptions Leitura = new() { AllowDuplicateProperties = false };
    private static readonly JsonSerializerOptions Escrita = new() { WriteIndented = true };

    public required Uri EnderecoPS3 { get; init; }
    public required string PastaRaiz
    {
        get;
        init => field = !string.IsNullOrEmpty(value) && Path.IsPathFullyQualified(value)
            ? Path.GetFullPath(value) : value;
    }
    public required string[] Perfis { get; init; }
    public required int TimeoutSegundos { get; init; }
    public int LimiteQuarentena { get; init; } = 3;
    public bool IncluirXmbEXmlhost { get; init; } = true;
    public required string[] ArquivosWebMan { get; init; }
    public string Arquivo { get; private set; } = "";

    public static string CaminhoPadrao() => Path.Combine(AppContext.BaseDirectory, "appsettings.json");

    public static Configuracao Carregar(string caminho)
    {
        caminho = Path.GetFullPath(caminho);
        if (!File.Exists(caminho))
        {
            using var modelo = typeof(Configuracao).Assembly.GetManifestResourceStream("PS3Backup.appsettings.json")
                ?? throw new InvalidDataException("O executável não contém o modelo de appsettings.json.");
            using var leitor = new StreamReader(modelo);
            GravarJson(caminho, leitor.ReadToEnd());
        }

        var config = JsonSerializer.Deserialize<Configuracao>(File.ReadAllText(caminho), Leitura)
            ?? throw new InvalidDataException("O arquivo appsettings.json está vazio.");

        if (config.EnderecoPS3 is not { IsAbsoluteUri: true, Scheme: "http" or "https",
                PathAndQuery: "/", Fragment: "", UserInfo: "" })
            throw new InvalidDataException("EnderecoPS3 deve ser uma URL HTTP ou HTTPS sem caminho ou credenciais.");

        if (string.IsNullOrWhiteSpace(config.PastaRaiz) || !Path.IsPathFullyQualified(config.PastaRaiz))
            throw new InvalidDataException("PastaRaiz deve ser um caminho absoluto.");

        if (config.Perfis is not { Length: > 0 } ||
            config.Perfis.Any(id => id is not { Length: 8 } || !id.All(char.IsAsciiDigit)) ||
            config.Perfis.Distinct().Count() != config.Perfis.Length)
            throw new InvalidDataException("Informe um ou mais Perfis distintos com oito dígitos cada.");

        const int maximoSegundos = (int)((uint.MaxValue - 1) / 1000);
        if (config.TimeoutSegundos is <= 0 or > maximoSegundos)
            throw new InvalidDataException($"TimeoutSegundos deve estar entre 1 e {maximoSegundos}.");
        if (config.LimiteQuarentena is < 1 or > 100)
            throw new InvalidDataException("LimiteQuarentena deve estar entre 1 e 100 por pasta de save.");

        var raiz = new Uri(config.EnderecoPS3, "/dev_hdd0/");
        if (config.ArquivosWebMan is not { Length: > 0 } || config.ArquivosWebMan.Any(rota =>
                string.IsNullOrWhiteSpace(rota) || !rota.StartsWith("/dev_hdd0/", StringComparison.Ordinal) ||
                !Uri.TryCreate(config.EnderecoPS3, rota, out var url) ||
                !WebManParser.NoEscopo(raiz, url) || url.AbsolutePath.EndsWith('/')))
            throw new InvalidDataException("ArquivosWebMan deve conter caminhos de arquivos em /dev_hdd0/.");

        var destinos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rota in config.ArquivosWebMan)
        {
            var nome = WebManParser.NomeLocal(new Uri(config.EnderecoPS3, rota));
            if (config.IncluirXmbEXmlhost && nome.Equals(PersonalizacaoXmb.PastaXmlhost, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"O nome {nome} está reservado para a pasta de backup do xmlhost.");
            if (!destinos.Add(nome))
                throw new InvalidDataException($"Mais de uma rota em ArquivosWebMan usa o nome local {nome}.");
        }

        config.Arquivo = caminho;
        return config;
    }

    public void SalvarEndereco(Uri endereco)
    {
        // Relê o JSON para preservar campos extras e edições feitas durante a procura.
        var original = File.ReadAllText(Arquivo);
        var json = JsonNode.Parse(original, documentOptions: new JsonDocumentOptions
            { AllowDuplicateProperties = false }) as JsonObject;
        if (json?[nameof(EnderecoPS3)] is not JsonValue valor || !valor.TryGetValue<string>(out var atual)
            || !Uri.TryCreate(atual, UriKind.Absolute, out var anterior) || anterior != EnderecoPS3)
            throw new InvalidDataException("O endereço no JSON mudou durante a busca. Alteração preservada.");

        json[nameof(EnderecoPS3)] = endereco.GetLeftPart(UriPartial.Authority);
        GravarJson(Arquivo, json.ToJsonString(Escrita) + Environment.NewLine, original);
    }

    private static void GravarJson(string caminho, string texto, string? original = null)
    {
        var temporario = $"{caminho}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporario, texto);
            if (original != null && File.ReadAllText(caminho) != original)
                throw new InvalidDataException("A configuração mudou durante a gravação do IP. Edição preservada.");
            File.Move(temporario, caminho, overwrite: original != null);
        }
        catch (IOException) when (original == null && File.Exists(caminho))
        {
            // Outra instância criou o arquivo primeiro. Carregar usará o conteúdo existente.
        }
        finally
        {
            File.Delete(temporario);
        }
    }
}
