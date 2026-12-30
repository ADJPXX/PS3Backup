using System.Text;

namespace PS3Backup;

internal sealed class RegistroBackup : TextWriter
{
    private const long Limite = 2 * 1024 * 1024;
    public static string Caminho => Path.Combine(AppContext.BaseDirectory, "PS3Backup.log");
    private readonly TextWriter _saida = Console.Out;
    private readonly TextWriter _erros = Console.Error;
    private readonly TextWriter _arquivo;
    private bool _fechado;
    public bool Disponivel { get; private set; } = true;
    public override Encoding Encoding => _arquivo.Encoding;

    public static RegistroBackup? TentarAbrir(string? caminho = null)
    {
        try
        {
            caminho ??= Caminho;
            var log = new FileInfo(caminho);
            if (log.Exists && log.Length >= Limite)
                File.Move(caminho, caminho + ".1", overwrite: true);

            return new RegistroBackup(new StreamWriter(caminho, append: true, new UTF8Encoding(false)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // O registro pode estar bloqueado. A cópia ainda deve ser tentada.
            return null;
        }
    }

    internal RegistroBackup(TextWriter arquivo)
    {
        _arquivo = arquivo;
        var sincronizado = Synchronized(this);
        Console.SetOut(sincronizado);
        Console.SetError(sincronizado);
    }

    public override void Write(char value) => Write(value.ToString());
    public override void Write(string? value) => Gravar(value, novaLinha: false);
    public override void WriteLine(string? value) => Gravar(value, novaLinha: true);
    public override void Flush() => Gravar(null, novaLinha: false);

    // Uma falha de disco durante o ciclo não deve interromper a cópia nem
    // transformar a mensagem de erro seguinte em outra exceção de gravação.
    private void Gravar(string? texto, bool novaLinha)
    {
        if (!Disponivel || _fechado)
            return;
        try
        {
            if (novaLinha)
                _arquivo.WriteLine(texto);
            else if (texto != null)
                _arquivo.Write(texto);
            _arquivo.Flush();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Disponivel = false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_fechado)
        {
            _fechado = true;
            Console.SetOut(_saida);
            Console.SetError(_erros);
            try
            {
                _arquivo.Dispose();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Disponivel = false;
            }
        }
        base.Dispose(disposing);
    }
}
