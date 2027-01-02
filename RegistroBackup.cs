using System.Text;

namespace PS3Backup;

internal sealed class RegistroBackup : TextWriter
{
    private const long Limite = 100L * 1024 * 1024;
    private const string NomeArquivo = "PS3Backup.log";
    public static string Caminho => Path.Combine(AppContext.BaseDirectory, NomeArquivo);
    private readonly TextWriter _saida = Console.Out;
    private readonly TextWriter _erros = Console.Error;
    private TextWriter _arquivo;
    private bool _fechado;
    private bool _inicioLinha = true;
    public bool Disponivel { get; private set; } = true;
    public override Encoding Encoding => _arquivo.Encoding;

    public static RegistroBackup? TentarAbrir(string? caminho = null, bool manterConsole = false)
    {
        try
        {
            caminho ??= Caminho;
            var cheio = new FileInfo(caminho) is { Exists: true, Length: >= Limite };
            var registro = new RegistroBackup(AbrirArquivo(caminho, cheio), manterConsole);
            registro.RemoverRegistroAntigo(caminho);
            return registro;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // O registro pode estar bloqueado. A cópia ainda deve ser tentada.
            return null;
        }
    }

    private void RemoverRegistroAntigo(string caminho)
    {
        // A rotação antiga mantinha uma cópia .1. Só a remova depois de
        // abrir o registro ativo e sem atingir outros arquivos da pasta.
        if (!string.Equals(Path.GetFileName(caminho), NomeArquivo, StringComparison.OrdinalIgnoreCase))
            return;

        var antigo = new FileInfo(caminho + ".1");
        try
        {
            if (!antigo.Exists || antigo.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return;
            antigo.Delete();
            WriteLine($"[Registro] Removido {antigo.Name} da rotação anterior.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WriteLine($"[Registro] [AVISO] Falha ao remover {antigo.Name}. Nova tentativa na próxima abertura. {ex.Message}");
        }
    }

    private static StreamWriter AbrirArquivo(string caminho, bool recriar)
    {
        if (recriar)
        {
            // Só descarta o registro anterior se o Windows aceitar a substituição.
            var novo = $"{caminho}.{Guid.NewGuid():N}.tmp";
            using (File.Open(novo, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            try
            {
                File.Move(novo, caminho, overwrite: true);
            }
            finally
            {
                File.Delete(novo);
            }
        }
        return new StreamWriter(caminho, append: true, new UTF8Encoding(false));
    }

    internal RegistroBackup(TextWriter arquivo, bool manterConsole = false)
    {
        _arquivo = arquivo;
        var sincronizado = Synchronized(this);
        Console.SetOut(manterConsole ? new Espelho(_saida, sincronizado) : sincronizado);
        Console.SetError(manterConsole ? new Espelho(_erros, sincronizado) : sincronizado);
    }

    // A execução avulsa continua exibindo a saída no terminal mesmo se o arquivo falhar.
    private sealed class Espelho(TextWriter console, TextWriter registro) : TextWriter
    {
        public override Encoding Encoding => console.Encoding;

        public override void Write(char value)
        {
            console.Write(value);
            registro.Write(value);
        }

        public override void WriteLine(string? value)
        {
            console.WriteLine(value);
            registro.WriteLine(value);
        }

        public override void Flush()
        {
            console.Flush();
            registro.Flush();
        }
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
            if (texto != null || novaLinha)
            {
                var linhas = (texto ?? "").ReplaceLineEndings("\n").Split('\n');
                for (int i = 0; i < linhas.Length; i++)
                {
                    bool terminar = novaLinha || i < linhas.Length - 1;
                    if (terminar || linhas[i].Length > 0)
                        GravarTrecho(linhas[i], terminar);
                }
            }
            else
                _arquivo.Flush();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Disponivel = false;
        }
    }

    private void GravarTrecho(string texto, bool terminar)
    {
        static string ComHora(string valor) => $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {valor}";

        var linha = _inicioLinha && texto.Length > 0 ? ComHora(texto) : texto;
        if (_arquivo is StreamWriter { BaseStream: FileStream arquivo })
        {
            // Inclui o horário, os acentos e a quebra de linha no tamanho real em UTF-8.
            // A mensagem que atingiria o limite já pertence ao novo registro.
            long bytes = Encoding.GetByteCount(linha) + (terminar ? Encoding.GetByteCount(_arquivo.NewLine) : 0);
            if (arquivo.Position + bytes >= Limite)
            {
                var caminho = arquivo.Name;
                _arquivo.Dispose();
                _arquivo = AbrirArquivo(caminho, recriar: true);
                if (bytes >= Limite)
                    linha = ComHora("[AVISO] Uma mensagem excedeu o limite do registro.");
                else if (!_inicioLinha && texto.Length > 0)
                    linha = ComHora(texto);
            }
        }

        if (terminar)
            _arquivo.WriteLine(linha);
        else
            _arquivo.Write(linha);
        _arquivo.Flush();
        _inicioLinha = terminar;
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
