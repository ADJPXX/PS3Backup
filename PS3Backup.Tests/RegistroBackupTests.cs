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
    public void RotacionaEmTrintaEDoisMibEMantemUmUnicoAnterior()
    {
        var pasta = Directory.CreateTempSubdirectory("PS3BackupLog-");
        try
        {
            var caminho = Path.Combine(pasta.FullName, "PS3Backup.log");
            File.WriteAllText(caminho + ".1", "registro mais antigo");
            using (var antigo = File.Create(caminho))
                antigo.SetLength(32 * 1024 * 1024);

            using (var registro = RegistroBackup.TentarAbrir(caminho))
            {
                Assert.NotNull(registro);
                Console.WriteLine("saída");
                Console.Error.WriteLine("erro");
                using var leitura = File.Open(caminho, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var leitor = new StreamReader(leitura);
                Assert.EndsWith("] saída", leitor.ReadLine());
                Assert.EndsWith("] erro", leitor.ReadLine());
            }
            using (var registro = RegistroBackup.TentarAbrir(caminho))
            {
                Assert.NotNull(registro);
                Console.WriteLine("segundo ciclo");
            }

            Assert.Equal(["saída", "erro", "segundo ciclo"], File.ReadLines(caminho).Select(l => l[26..]));
            Assert.Equal(32 * 1024 * 1024, new FileInfo(caminho + ".1").Length);
            Assert.Equal(2, pasta.GetFiles().Length);
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TodasAsLinhasRecebemHorarioInclusiveSucessoETrechos(bool manterConsole)
    {
        var destino = new StringWriter();
        using (new RegistroBackup(destino, manterConsole))
        {
            Console.Write("Conferindo ");
            Console.WriteLine("pasta");
            Console.WriteLine("Sem mudanças\r\nCópia concluída");
            Console.Error.WriteLine("Falha\ndetalhe");
        }
        var linhas = destino.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.All(linhas, l => Assert.Matches(@"^\[\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}\] ", l));
        Assert.Equal(["Conferindo pasta", "Sem mudanças", "Cópia concluída", "Falha", "detalhe"],
            linhas.Select(l => l[26..]));
    }

    [Fact]
    public void AvisoIdentificaSaveEMotivoMesmoComVariasOcorrencias()
    {
        var resumo = new ResumoBackup();
        resumo.RegistrarFalha("Trophy", "HTTP 500", item: "NPWR00132_00");
        resumo.IniciarConferencia();
        resumo.RegistrarSave("00000006", @"D:\Save", @"D:\Save\Gran Turismo 6\BCJS37016-GAME6",
            new(SituacaoSave.Rejeitado, "O jogo ainda está gravando. " + new string('a', 400)));
        var aviso = resumo.CriarAviso(true)!.Value;
        Assert.Contains("REJEITADA", aviso.Titulo);
        Assert.Contains(@"Gran Turismo 6\BCJS37016-GAME6", aviso.Texto);
        Assert.Contains("00000006", aviso.Texto);
        Assert.Contains("Conferência", aviso.Texto);
        Assert.Contains("ainda está gravando", aviso.Texto);
        Assert.Contains("Mais 1", aviso.Texto);
        Assert.Contains("Clique", aviso.Texto);
        Assert.True(aviso.Texto.Length <= 255);
        Assert.Contains("Registro indisponível", resumo.CriarAviso(false)!.Value.Texto);
    }

    [Fact]
    public void ListaArquivosNovosRemovidosEAlteradosSemRepetirInalterados()
    {
        var log = new StringWriter();
        using var registro = new RegistroBackup(log);
        static ItemWebMan Item(string nome, long tamanho) =>
            new(new Uri($"http://ps3/dev_hdd0/home/00000006/savedata/JOGO/{nome}"), nome, false, tamanho);

        ConferenciaBackup.RegistrarDiferencas(
            [Item("igual", 1), Item("removido", 2), Item("dados", 3)],
            [Item("novo", 5), Item("dados", 4), Item("igual", 1)], "Conferência");

        var linhas = log.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, linhas.Length);
        Assert.Contains(linhas, l => l.Contains("[NOVO]") && l.Contains("/novo"));
        Assert.Contains(linhas, l => l.Contains("[AUSENTE]") && l.Contains("/removido"));
        Assert.Contains(linhas, l => l.Contains("[ALTERADO]") && l.Contains("/dados") &&
                                     l.Contains("3 bytes") && l.Contains("4 bytes"));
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
