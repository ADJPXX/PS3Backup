using System.Security.Cryptography;
using System.Text.Json;

namespace PS3Backup;

internal sealed class IndiceBackup
{
    private sealed record Registro(long Tamanho, DateTime? Modificado, string Sha256,
        DateTime? CopiadoEmUtc = null);

    private readonly string _arquivo;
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
            using var origem = File.OpenRead(_arquivo);
            _itens = JsonSerializer.Deserialize<Dictionary<string, Registro>>(origem)
                ?? throw new JsonException("Índice vazio.");
        }
        catch (JsonException)
        {
            Console.WriteLine("[AVISO] Índice inválido. Os arquivos serão baixados para reconstruí-lo.");
        }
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
            ? registro.CopiadoEmUtc is not DateTime copia || modificado >= copia.AddMinutes(-1)
            : modificado != registro.Modificado)
            return false;

        var local = new FileInfo(caminho);
        if (!local.Exists || local.Length != registro.Tamanho ||
            await CalcularHashAsync(caminho, token) != registro.Sha256)
            return false;

        // Se o arquivo foi copiado no minuto que o webMAN ainda exibia, uma
        // segunda gravação no mesmo minuto pode ter mantido tamanho e data.
        var inicioCopia = registro.CopiadoEmUtc ?? local.LastWriteTimeUtc;
        if (modificado.Second == 0 && inicioCopia >= modificado &&
            inicioCopia - modificado < TimeSpan.FromMinutes(1))
            return false;

        if (migrando)
        {
            _itens[chave] = registro with { Modificado = modificado, CopiadoEmUtc = null };
            _alterado = true;
        }
        return true;
    }

    public async Task RegistrarAsync(ItemWebMan item, string caminho, DateTime inicioCopiaUtc, CancellationToken token)
    {
        var chave = item.Url.AbsolutePath;
        if (item.Tamanho is not long tamanho || item.Modificado is not DateTime modificado)
        {
            // Sem metadados confiáveis, voltar a conferir por download na próxima execução.
            _alterado |= _itens.Remove(chave);
            return;
        }

        var registro = new Registro(tamanho, modificado, await CalcularHashAsync(caminho, token), inicioCopiaUtc);
        if (!_itens.TryGetValue(chave, out var salvo) || salvo != registro)
        {
            _itens[chave] = registro;
            _alterado = true;
        }
    }

    private static async Task<string> CalcularHashAsync(string caminho, CancellationToken token)
    {
        await using var arquivo = File.OpenRead(caminho);
        return Convert.ToHexString(await SHA256.HashDataAsync(arquivo, token));
    }

    public void Salvar()
    {
        if (!_alterado)
            return;

        var temporario = $"{_arquivo}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var destino = new FileStream(temporario, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(destino, _itens);

            File.Move(temporario, _arquivo, overwrite: true);
            _alterado = false;
        }
        finally
        {
            File.Delete(temporario);
        }
    }
}
