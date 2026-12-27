using System.Text.Json;
using System.Text.Json.Nodes;

namespace PS3Backup;

internal sealed class Configuracao
{
    public required Uri EnderecoPS3 { get; init; }
    public required string PastaRaiz { get; init; }
    public required string[] Perfis { get; init; }
    public required int TimeoutSegundos { get; init; }
    public required string[] ArquivosWebMan { get; init; }
    public string Arquivo { get; private set; } = "";

    public static string CaminhoPadrao()
    {
        // Com dotnet run, mantém a alteração no projeto mesmo após uma limpeza de bin.
        var projeto = Directory.GetCurrentDirectory();
        var bin = Path.Combine(projeto, "bin") + Path.DirectorySeparatorChar;
        var pasta = AppContext.BaseDirectory.StartsWith(bin, StringComparison.OrdinalIgnoreCase)
                    && File.Exists(Path.Combine(projeto, "PS3Backup.csproj"))
            ? projeto
            : AppContext.BaseDirectory;
        return Path.Combine(pasta, "appsettings.json");
    }

    public static Configuracao Carregar(string caminho)
    {
        var config = JsonSerializer.Deserialize<Configuracao>(File.ReadAllText(caminho))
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

        var raiz = new Uri(config.EnderecoPS3, "/dev_hdd0/");
        if (config.ArquivosWebMan is not { Length: > 0 } || config.ArquivosWebMan.Any(rota =>
                string.IsNullOrWhiteSpace(rota) || !rota.StartsWith("/dev_hdd0/", StringComparison.Ordinal) ||
                !Uri.TryCreate(config.EnderecoPS3, rota, out var url) ||
                !WebManParser.NoEscopo(raiz, url) || url.AbsolutePath.EndsWith('/')))
            throw new InvalidDataException("ArquivosWebMan deve conter caminhos de arquivos em /dev_hdd0/.");

        config.Arquivo = Path.GetFullPath(caminho);
        return config;
    }

    public void SalvarEndereco(Uri endereco)
    {
        // Relê o JSON para preservar campos extras e edições feitas durante a procura.
        var json = JsonNode.Parse(File.ReadAllText(Arquivo)) as JsonObject;
        if (json?[nameof(EnderecoPS3)] is not JsonValue valor || !valor.TryGetValue<string>(out var atual)
            || !Uri.TryCreate(atual, UriKind.Absolute, out var anterior) || anterior != EnderecoPS3)
            throw new InvalidDataException("O endereço no JSON mudou durante a busca. Alteração preservada.");

        json[nameof(EnderecoPS3)] = endereco.GetLeftPart(UriPartial.Authority);
        var temporario = $"{Arquivo}.{Guid.NewGuid():N}.tmp";
        try
        {
            var texto = json.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(temporario, texto + Environment.NewLine);
            File.Move(temporario, Arquivo, overwrite: true);
        }
        finally
        {
            File.Delete(temporario);
        }
    }
}
