using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace PS3Backup;

internal static class ValidadorSave
{
    // Uma inconsistência estrutural impede a publicação. Indícios que dependem
    // do formato do jogo merecem revisão e vão para a quarentena.
    public static List<string> Verificar(string pasta, IEnumerable<string> anteriores, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!LerSfo(Path.Combine(pasta, "PARAM.SFO"), out _))
            throw new InvalidDataException("PARAM.SFO ausente, truncado ou com estrutura inválida.");

        var versoes = anteriores.TakeLast(3).ToArray();
        var suspeitas = new List<string>();
        var pfd = Path.Combine(pasta, "PARAM.PFD");
        if (File.Exists(pfd) && !PfdReconhecido(pfd))
            suspeitas.Add("PARAM.PFD com tamanho ou cabeçalho inesperado.");
        var icone = Path.Combine(pasta, "ICON0.PNG");
        if (File.Exists(icone) && !PngValido(icone))
            suspeitas.Add("ICON0.PNG incompleto ou ilegível.");

        bool temDados = false;
        byte[]? buffer = null;
        foreach (string caminho in Directory.EnumerateFiles(pasta, "*", SearchOption.AllDirectories))
        {
            token.ThrowIfCancellationRequested();
            string nome = Path.GetRelativePath(pasta, caminho);
            long tamanho = new FileInfo(caminho).Length;
            var arquivos = versoes.Select(v => new FileInfo(Path.Combine(v, nome))).Where(f => f.Exists).ToArray();
            var tamanhos = arquivos.Select(f => f.Length).ToArray();
            if (tamanho == 0 && tamanhos.Any(t => t > 0))
                throw new InvalidDataException($"O arquivo {nome} ficou vazio.");

            if (nome.ToUpperInvariant() is "PARAM.SFO" or "PARAM.PFD" or "ICON0.PNG" or "ICON1.PAM"
                or "PIC1.PNG" or "SND0.AT3")
                continue;

            temDados |= tamanho > 0;
            if (tamanho == 0)
                suspeitas.Add($"{nome} está vazio.");
            if (tamanhos.Length > 0)
            {
                // A mediana reduz o efeito de uma única versão excepcionalmente grande.
                var referencia = tamanhos.Length == 3 ? tamanhos.Order().ElementAt(1) : tamanhos[^1];
                if (referencia >= 1024 && tamanho <= referencia / 4)
                    suspeitas.Add($"{nome} diminuiu de {referencia:N0} para {tamanho:N0} bytes.");
            }
            if (tamanho > 0 && ZerosAnormais(caminho, arquivos.LastOrDefault(), buffer ??= new byte[65536], token))
                suspeitas.Add($"{nome} contém uma quantidade anormal de bytes zerados.");
        }
        if (!temDados)
            suspeitas.Add("Nenhum arquivo de progresso com conteúdo foi identificado.");
        return suspeitas;
    }

    internal static bool LerSfo(string caminho, out string? titulo)
    {
        titulo = null;
        if (!File.Exists(caminho) || File.GetAttributes(caminho).HasFlag(FileAttributes.ReparsePoint))
            return false;

        using var arquivo = File.OpenRead(caminho);
        if (arquivo.Length is < 20 or > 1024 * 1024)
            return false;
        var bytes = new byte[arquivo.Length];
        arquivo.ReadExactly(bytes);
        if (!bytes.AsSpan(0, 4).SequenceEqual("\0PSF"u8) || BitConverter.ToUInt32(bytes, 4) != 0x101)
            return false;

        long chaves = BitConverter.ToUInt32(bytes, 8);
        long dados = BitConverter.ToUInt32(bytes, 12);
        long quantidade = BitConverter.ToUInt32(bytes, 16);
        if (quantidade is 0 or > 4096 || 20 + quantidade * 16 > chaves || chaves >= dados || dados >= bytes.Length)
            return false;

        var nomes = new HashSet<string>(StringComparer.Ordinal);
        string? nomeJogo = null;
        for (int i = 0; i < quantidade; i++)
        {
            int entrada = 20 + 16 * i;
            long chave = chaves + BitConverter.ToUInt16(bytes, entrada);
            var tipo = BitConverter.ToUInt16(bytes, entrada + 2);
            var tamanho = BitConverter.ToUInt32(bytes, entrada + 4);
            var capacidade = BitConverter.ToUInt32(bytes, entrada + 8);
            long inicio = dados + BitConverter.ToUInt32(bytes, entrada + 12);
            if (chave >= dados || tamanho > capacidade || capacidade == 0 || inicio + capacidade > bytes.Length ||
                tipo is not (0x0004 or 0x0204 or 0x0404) || (tipo == 0x0404 && tamanho != 4))
                return false;
            var texto = bytes.AsSpan((int)chave, (int)(dados - chave));
            var fim = texto.IndexOf((byte)0);
            if (fim is <= 0 or > 255)
                return false;
            var nome = System.Text.Encoding.ASCII.GetString(texto[..fim]);
            if (!nomes.Add(nome))
                return false;
            if (nome == "TITLE" && tipo == 0x0204 && tamanho is > 0 and <= 4096)
            {
                var valor = bytes.AsSpan((int)inicio, (int)tamanho);
                var terminador = valor.IndexOf((byte)0);
                nomeJogo = System.Text.Encoding.UTF8.GetString(terminador < 0 ? valor : valor[..terminador]);
            }
        }
        titulo = nomeJogo;
        return true;
    }

    // Verifica apenas o formato observado nas cópias locais, sem autenticar o save.
    private static bool PfdReconhecido(string caminho)
    {
        using var arquivo = File.OpenRead(caminho);
        if (arquivo.Length != 32768)
            return false;
        Span<byte> bytes = new byte[32768];
        arquivo.ReadExactly(bytes);
        return bytes[..8].SequenceEqual("\0\0\0\0PFDB"u8) &&
               BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]) is 3 or 4 &&
               bytes[16..].ContainsAnyExcept((byte)0);
    }

    private static bool PngValido(string caminho)
    {
        using var arquivo = File.OpenRead(caminho);
        if (arquivo.Length is < 45 or > 16 * 1024 * 1024)
            return false;
        Span<byte> inicio = stackalloc byte[24];
        arquivo.ReadExactly(inicio);
        if (!inicio[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !inicio[12..16].SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(inicio[16..]) is 0 or > 4096 ||
            BinaryPrimitives.ReadUInt32BigEndian(inicio[20..]) is 0 or > 4096)
            return false;
        arquivo.Seek(-12, SeekOrigin.End);
        Span<byte> fim = stackalloc byte[12];
        arquivo.ReadExactly(fim);
        if (!fim.SequenceEqual(new byte[] { 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130 }))
            return false;
        arquivo.Position = 0;
        try
        {
            using var imagem = Image.FromStream(arquivo, useEmbeddedColorManagement: false, validateImageData: true);
            return imagem.RawFormat.Guid == System.Drawing.Imaging.ImageFormat.Png.Guid;
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or OutOfMemoryException)
        {
            return false;
        }
    }

    private static bool ZerosAnormais(string caminho, FileInfo? anterior, byte[] buffer, CancellationToken token)
    {
        if (anterior is not { Length: > 0 })
            return ZerosSemHistorico(caminho, buffer, token);

        var atual = MedirZeros(caminho, buffer, token);
        // Jogos podem reservar espaço no fim do arquivo e manter pequenos campos zerados.
        var quaseZerado = atual.Tamanho >= 4096 && atual.Total >= atual.Tamanho * 0.99;
        var trechoLongo = atual.Maior >= 65536 && atual.Maior >= atual.Tamanho / 2;
        if (atual.Total != atual.Tamanho && !quaseZerado && !trechoLongo)
            return false;

        var antes = MedirZeros(anterior.FullName, buffer, token);
        return (atual.Total == atual.Tamanho && antes.Total != antes.Tamanho) ||
               atual.Total / (double)atual.Tamanho - antes.Total / (double)antes.Tamanho >= 0.25 ||
               atual.Maior - antes.Maior >= 65536;
    }

    private static bool ZerosSemHistorico(string caminho, byte[] buffer, CancellationToken token)
    {
        using var arquivo = File.OpenRead(caminho);
        var tamanho = arquivo.Length;
        if (tamanho < 128)
            return false;

        // Abaixo de 64 KiB, só arquivos totalmente zerados são suspeitos.
        // A partir disso, interrompa assim que 99,9% de zeros já forem impossíveis.
        long tolerancia = tamanho < 65536 ? 0 : tamanho / 1000;
        int lidos;
        while ((lidos = arquivo.Read(buffer)) > 0)
        {
            token.ThrowIfCancellationRequested();
            tolerancia -= lidos - buffer.AsSpan(0, lidos).Count((byte)0);
            if (tolerancia < 0)
                return false;
        }
        return true;
    }

    private static (long Tamanho, long Total, long Maior) MedirZeros(
        string caminho, byte[] buffer, CancellationToken token)
    {
        using var arquivo = File.OpenRead(caminho);
        long zeros = 0, sequencia = 0, maior = 0;
        int lidos;
        while ((lidos = arquivo.Read(buffer)) > 0)
        {
            token.ThrowIfCancellationRequested();
            // Procura blocos inteiros e preserva a sequência entre leituras.
            var restante = buffer.AsSpan(0, lidos);
            while (!restante.IsEmpty)
            {
                int inicio = restante.IndexOf((byte)0);
                if (inicio != 0)
                    sequencia = 0;
                if (inicio < 0)
                    break;
                restante = restante[inicio..];
                int fim = restante.IndexOfAnyExcept((byte)0);
                int quantidade = fim < 0 ? restante.Length : fim;
                zeros += quantidade;
                sequencia += quantidade;
                maior = Math.Max(maior, sequencia);
                restante = restante[quantidade..];
            }
        }
        return (arquivo.Length, zeros, maior);
    }
}
