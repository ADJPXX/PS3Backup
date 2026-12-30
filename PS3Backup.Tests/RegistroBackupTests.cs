using Xunit;

namespace PS3Backup.Tests;

// A troca de Console.Out e Console.Error afeta todo o processo de testes.
[CollectionDefinition("Registro do console", DisableParallelization = true)]
public sealed class ColecaoRegistro { }

[Collection("Registro do console")]
public sealed class RegistroBackupTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UmaFalhaDeDiscoNaoInterrompeOCicloNemImpedeRestaurarOConsole(bool falhaNoFechamento)
    {
        var saida = Console.Out;
        var erros = Console.Error;
        var destino = new EscritaComFalha(falhaNoFechamento);
        var registro = new RegistroBackup(destino);
        using (registro)
        {
            Console.WriteLine("Primeira mensagem");
            Console.Error.WriteLine("Segunda mensagem");
            Assert.Equal(falhaNoFechamento, registro.Disponivel);
        }
        Assert.False(registro.Disponivel);
        Assert.Same(saida, Console.Out);
        Assert.Same(erros, Console.Error);
        Assert.Equal(falhaNoFechamento ? 2 : 1, destino.Tentativas);
    }

    [Fact]
    public void RotacionaEmDoisMibEMantemUmUnicoAnterior()
    {
        var pasta = Directory.CreateTempSubdirectory("PS3BackupLog-");
        try
        {
            var caminho = Path.Combine(pasta.FullName, "PS3Backup.log");
            File.WriteAllText(caminho + ".1", "registro mais antigo");
            File.WriteAllText(caminho, new string('a', 2 * 1024 * 1024));

            using (var registro = RegistroBackup.TentarAbrir(caminho))
            {
                Assert.NotNull(registro);
                Console.WriteLine("saída");
                Console.Error.WriteLine("erro");
                using var leitura = File.Open(caminho, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var leitor = new StreamReader(leitura);
                Assert.Equal("saída", leitor.ReadLine());
                Assert.Equal("erro", leitor.ReadLine());
            }
            using (var registro = RegistroBackup.TentarAbrir(caminho))
            {
                Assert.NotNull(registro);
                Console.WriteLine("segundo ciclo");
            }

            Assert.Equal(["saída", "erro", "segundo ciclo"], File.ReadAllLines(caminho));
            Assert.Equal(2 * 1024 * 1024, new FileInfo(caminho + ".1").Length);
            Assert.Equal(2, pasta.GetFiles().Length);
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    [Fact]
    public void LogBloqueadoPreservaSaidasDoConsole()
    {
        var saida = Console.Out;
        var erros = Console.Error;
        var caminho = Path.GetTempFileName();
        try
        {
            using var bloqueio = File.Open(caminho, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            using var registro = RegistroBackup.TentarAbrir(caminho);
            Assert.Null(registro);
            Assert.Same(saida, Console.Out);
            Assert.Same(erros, Console.Error);
        }
        finally
        {
            File.Delete(caminho);
        }
    }

    private sealed class EscritaComFalha(bool falhaNoFechamento) : StringWriter
    {
        public int Tentativas { get; private set; }

        public override void WriteLine(string? value)
        {
            Tentativas++;
            if (!falhaNoFechamento)
                throw new IOException("Disco cheio.");
            base.WriteLine(value);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && falhaNoFechamento)
                throw new IOException("Gravação incompleta.");
        }
    }
}
