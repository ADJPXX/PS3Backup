using System.Text;

namespace PS3Backup;

internal sealed class RegistroBackup : IDisposable
{
    private const long Limite = 2 * 1024 * 1024;
    public static string Caminho => Path.Combine(AppContext.BaseDirectory, "PS3Backup.log");
    private readonly TextWriter _saida = Console.Out;
    private readonly TextWriter _erros = Console.Error;
    private readonly StreamWriter _arquivo;

    public static RegistroBackup? TentarAbrir()
    {
        try
        {
            return new RegistroBackup();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // O registro pode estar bloqueado. A cópia ainda deve ser tentada.
            return null;
        }
    }

    private RegistroBackup()
    {
        var log = new FileInfo(Caminho);
        if (log.Exists && log.Length >= Limite)
            File.Move(Caminho, Caminho + ".1", overwrite: true);

        _arquivo = new StreamWriter(Caminho, append: true, new UTF8Encoding(false)) { AutoFlush = true };
        Console.SetOut(_arquivo);
        Console.SetError(_arquivo);
    }

    public void Dispose()
    {
        Console.SetOut(_saida);
        Console.SetError(_erros);
        _arquivo.Dispose();
    }
}
