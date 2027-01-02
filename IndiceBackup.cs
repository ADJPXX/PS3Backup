using System.Security.Cryptography;
using System.Text.Json;

namespace PS3Backup;

internal sealed class IndiceBackup
{
    private sealed record Registro(long Tamanho, DateTime? Modificado, string Sha256,
        DateTime? CopiadoEmUtc = null);

    private static readonly JsonSerializerOptions Leitura = new() { AllowDuplicateProperties = false };
    private readonly string _arquivo;
    private byte[]? _hashOriginal;
    private readonly Dictionary<string, Registro> _itens = new(StringComparer.Ordinal);
    private bool _alterado;

    public bool TemRegistros => _itens.Count != 0;
    public int Quantidade => _itens.Count;

    public IndiceBackup(string raiz)
    {
        _arquivo = Path.Combine(raiz, ".ps3backup.json");
        if (!File.Exists(_arquivo))
            return;

        try
        {
            var bytes = File.ReadAllBytes(_arquivo);
            _hashOriginal = SHA256.HashData(bytes);
            ReadOnlySpan<byte> json = bytes;
            var bom = System.Text.Encoding.UTF8.Preamble;
            if (json.StartsWith(bom))
                json = json[bom.Length..];
            _itens = JsonSerializer.Deserialize<Dictionary<string, Registro>>(json, Leitura)
                ?? throw new JsonException("Índice vazio.");
        }
        catch (JsonException)
        {
            Console.WriteLine("[AVISO] Índice inválido. Os arquivos serão baixados para reconstruí-lo.");
        }
    }

    // Usado somente na migração de troféus sem identificação local do perfil.
    public string? PerfilTrofeus()
    {
        string? anterior = null;
        foreach (var caminho in _itens.Keys)
        {
            if (!caminho.StartsWith("/dev_hdd0/home/", StringComparison.Ordinal))
                continue;
            var partes = caminho.Split('/');
            if (partes is not ["", "dev_hdd0", "home", { Length: 8 } perfil, "trophy", ..] ||
                !perfil.All(char.IsAsciiDigit))
                continue;
            if (anterior != null && anterior != perfil)
                throw new InvalidDataException("Há troféus de vários perfis no índice. " +
                    "Confira a coleção antiga e use uma raiz separada para o perfil único.");
            anterior = perfil;
        }
        return anterior;
    }

    // O caminho remoto inclui o perfil e continua válido mesmo quando o PS3 muda de IP.
    public async Task<bool> EstaAtualizadoAsync(ItemWebMan item, string caminho, CancellationToken token)
    {
        var chave = item.Url.AbsolutePath;
        if (!_itens.TryGetValue(chave, out var registro) || registro == null ||
            item.Tamanho != registro.Tamanho || item.Modificado is not DateTime modificado)
            return false;

        // A migração do inventário anterior fornece o hash verificado e a hora da cópia,
        // mas não a data remota. Trate o minuto da cópia como ambíguo e baixe de novo.
        bool migrando = registro.Modificado == null;
        if (migrando
            ? registro.CopiadoEmUtc is not DateTime copia || copia - modificado <= TimeSpan.FromMinutes(1)
            : modificado != registro.Modificado)
            return false;

        // Se o arquivo foi copiado no minuto que o webMAN ainda exibia, uma
        // segunda gravação no mesmo minuto pode ter mantido tamanho e data.
        var inicioCopia = registro.CopiadoEmUtc ?? File.GetLastWriteTimeUtc(caminho);
        if (MinutoAmbiguo(inicioCopia, modificado))
            return false;
        if (!await ConteudoConfereAsync(item, caminho, token))
            return false;

        if (migrando)
        {
            _itens[chave] = registro with { Modificado = modificado, CopiadoEmUtc = null };
            _alterado = true;
        }
        return true;
    }

    // A conferência final pode encontrar os mesmos metadados depois de duas
    // gravações no minuto da cópia. Nessa janela os bytes precisam ser relidos.
    public bool PrecisaReler(ItemWebMan item) =>
        item.Modificado is { Second: 0 } remoto &&
        _itens.TryGetValue(item.Url.AbsolutePath, out var registro) &&
        registro?.CopiadoEmUtc is DateTime copia && MinutoAmbiguo(copia, remoto);

    private static bool MinutoAmbiguo(DateTime copia, DateTime remoto) =>
        remoto.Second == 0 && (MesmoMinuto(copia, remoto) || MesmoMinuto(copia.ToLocalTime(), remoto));

    private static bool MesmoMinuto(DateTime copia, DateTime remoto) =>
        copia >= remoto && copia - remoto < TimeSpan.FromMinutes(1);

    public async Task<bool> ConteudoConfereAsync(ItemWebMan item, string caminho, CancellationToken token)
    {
        if (!_itens.TryGetValue(item.Url.AbsolutePath, out var registro) || registro == null)
            return false;
        var local = new FileInfo(caminho);
        return local.Exists && !local.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
               local.Length == registro.Tamanho && await CalcularHashAsync(caminho, token) == registro.Sha256;
    }

    public async Task RegistrarAsync(ItemWebMan item, string caminho, DateTime inicioCopiaUtc, CancellationToken token)
    {
        var hash = item.Tamanho.HasValue && item.Modificado.HasValue
            ? await CalcularHashAsync(caminho, token) : null;
        Registrar(item, hash, inicioCopiaUtc);
    }

    public void Registrar(ItemWebMan item, string? hash, DateTime inicioCopiaUtc)
    {
        var chave = item.Url.AbsolutePath;
        if (hash == null || item.Tamanho is not long tamanho || item.Modificado is not DateTime modificado)
        {
            // Sem metadados confiáveis, voltar a conferir por download na próxima execução.
            _alterado |= _itens.Remove(chave);
            return;
        }

        var registro = new Registro(tamanho, modificado, hash, inicioCopiaUtc);
        if (!_itens.TryGetValue(chave, out var salvo) || salvo != registro)
        {
            _itens[chave] = registro;
            _alterado = true;
        }
    }

    internal static async Task<string> CalcularHashAsync(string caminho, CancellationToken token)
    {
        await using var arquivo = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(arquivo, token));
    }

    public void Salvar()
    {
        if (!_alterado)
            return;

        var temporario = $"{_arquivo}.{Guid.NewGuid():N}.tmp";
        try
        {
            var dados = JsonSerializer.SerializeToUtf8Bytes(_itens);
            using (var destino = new FileStream(temporario, FileMode.CreateNew, FileAccess.Write))
                destino.Write(dados);

            // Uma restauração ou edição pode ter ocorrido enquanto o PS3 era consultado.
            // Se não havia índice, a própria troca sem sobrescrita protege um recém-criado.
            if (_hashOriginal != null)
            {
                using var atual = File.OpenRead(_arquivo);
                if (!SHA256.HashData(atual).AsSpan().SequenceEqual(_hashOriginal))
                    throw new InvalidDataException("O índice mudou durante o backup. Alteração local preservada.");
            }
            File.Move(temporario, _arquivo, overwrite: _hashOriginal != null);
            _hashOriginal = SHA256.HashData(dados);
            _alterado = false;
            Console.WriteLine($"[Índice] Atualizado em {_arquivo} | {_itens.Count} registro(s)");
        }
        finally
        {
            File.Delete(temporario);
        }
    }
}
