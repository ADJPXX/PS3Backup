using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PS3Backup;

internal sealed record ConexaoPS3(Uri Endereco, Uri? Pasta = null, List<ItemWebMan>? Itens = null);

internal sealed class LocalizadorPS3(ClienteWebMan cliente)
{
    public async Task<ConexaoPS3?> LocalizarAsync(Configuracao config, CancellationToken cancelamento,
        IEnumerable<IPAddress>? candidatos = null)
    {
        var atual = config.EnderecoPS3;
        var conexao = await VerificarAsync(atual, config, false, cancelamento);
        if (conexao != null)
            return conexao;

        Console.WriteLine($"[AVISO] webMAN indisponível em {atual}. Procurando o PS3 na rede local...");
        var locais = (candidatos ?? EnderecosLocais(atual)).ToArray();
        for (int i = 0; i < locais.Length; i++)
        {
            cancelamento.ThrowIfCancellationRequested();
            if (i % 32 == 0)
                Console.WriteLine($"[Busca] Verificando endereço {i + 1} de {locais.Length}...");

            var endereco = new UriBuilder(atual) { Host = locais[i].ToString() }.Uri;
            if (endereco == atual)
                continue;

            conexao = await VerificarAsync(endereco, config, true, cancelamento);
            if (conexao != null)
                return conexao;
        }
        return null;
    }

    private async Task<ConexaoPS3?> VerificarAsync(Uri endereco, Configuracao config, bool descoberta,
        CancellationToken cancelamento)
    {
        // O endereço gravado pode ter sido atribuído a outro dispositivo da LAN.
        bool confirmarWebMan = descoberta || IPAddress.TryParse(endereco.Host, out var ip) && Privado(ip);
        try
        {
            foreach (var perfil in config.Perfis)
            {
                foreach (var pasta in new[] { "savedata", "trophy" })
                {
                    var url = new Uri(endereco, $"/dev_hdd0/home/{perfil}/{pasta}/");
                    try
                    {
                        var html = await cliente.LerPastaAsync(url, cancelamento, descoberta);
                        var itens = WebManParser.Listar(html, url, url, confirmarWebMan).ToList();
                        return new ConexaoPS3(endereco, url, itens);
                    }
                    catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound ||
                        (!descoberta && ex.StatusCode >= HttpStatusCode.InternalServerError))
                    {
                        // Uma pasta ausente ou com erro não significa que o console mudou de endereço.
                    }
                }
            }

            // Se o perfil ainda não tem saves nem troféus, permite copiar a configuração
            // do PS3 conhecido. Um arquivo isolado nunca autoriza gravar um IP novo.
            if (!descoberta && await cliente.TemConfiguracaoAsync(new Uri(endereco, config.ArquivosWebMan[0]), cancelamento))
                return new ConexaoPS3(endereco);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException
                                   or IOException or InvalidDataException or InvalidOperationException)
        {
            if (!descoberta)
                Console.WriteLine($"[AVISO] {endereco} | {ex.Message}");
        }
        return null;
    }

    private static IEnumerable<IPAddress> EnderecosLocais(Uri endereco)
    {
        if (!IPAddress.TryParse(endereco.Host, out var anterior) || !Privado(anterior))
            return [];

        var redes = NetworkInterface.GetAllNetworkInterfaces()
            .Where(rede => rede.OperationalStatus == OperationalStatus.Up &&
                           rede.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
            .Select(rede => rede.GetIPProperties())
            .SelectMany(rede => rede.UnicastAddresses
                .Where(ip => Privado(ip.Address) && ip.PrefixLength is > 0 and <= 30)
                .Select(ip => new
                {
                    ip.Address,
                    ip.PrefixLength,
                    ComGateway = rede.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork),
                    MesmaRede = MesmaRede(ip.Address, ip.PrefixLength, anterior)
                }))
            .Where(rede => rede.MesmaRede || rede.ComGateway)
            .OrderByDescending(rede => rede.MesmaRede)
            .ThenByDescending(rede => rede.ComGateway);

        var local = redes.FirstOrDefault();
        return local == null ? [] : Vizinhos(local.Address, local.PrefixLength, anterior);
    }

    private static bool Privado(IPAddress ip) =>
        ip.AddressFamily == AddressFamily.InterNetwork &&
        ip.GetAddressBytes() is [10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..];

    internal static bool MesmaRede(IPAddress local, int prefixo, IPAddress anterior)
    {
        // O endereço da interface contém bits de host. Compare apenas os bits de rede.
        if (prefixo is < 1 or > 30 || !Privado(local) || !Privado(anterior))
            return false;
        var a = BinaryPrimitives.ReadUInt32BigEndian(local.GetAddressBytes());
        var b = BinaryPrimitives.ReadUInt32BigEndian(anterior.GetAddressBytes());
        return (a >> (32 - prefixo)) == (b >> (32 - prefixo));
    }

    internal static IEnumerable<IPAddress> Vizinhos(IPAddress local, int prefixo, IPAddress anterior)
    {
        // No máximo um bloco /24 da LAN, respeitando máscaras menores e excluindo rede e broadcast.
        var bytes = local.GetAddressBytes();
        int tamanho = 1 << (32 - Math.Max(24, prefixo));
        int inicio = bytes[3] / tamanho * tamanho;
        int preferido = anterior.GetAddressBytes()[3];
        foreach (int ultimo in Enumerable.Range(inicio + 1, tamanho - 2).OrderBy(n => Math.Abs(n - preferido)))
        {
            bytes[3] = (byte)ultimo;
            var ip = new IPAddress(bytes);
            if (!ip.Equals(local) && !ip.Equals(anterior))
                yield return ip;
        }
    }
}
