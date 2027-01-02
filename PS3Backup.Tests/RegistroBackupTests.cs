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
    public void RemoveSoACopiaAntigaDe32MiBEPreservaORegistroAtivo()
    {
        var pasta = Directory.CreateTempSubdirectory("PS3BackupLog-");
        try
        {
            var caminho = Path.Combine(pasta.FullName, "PS3Backup.log");
            File.WriteAllText(caminho, "ciclo anterior" + Environment.NewLine);
            using (var antigo = File.Create(caminho + ".1"))
                antigo.SetLength(32L * 1024 * 1024);
            File.WriteAllText(caminho + ".10", "outro arquivo");

            using (var registro = RegistroBackup.TentarAbrir(caminho))
            {
                Assert.NotNull(registro);
                Assert.False(File.Exists(caminho + ".1"));
                Console.WriteLine("ciclo atual");
            }

            Assert.Equal("outro arquivo", File.ReadAllText(caminho + ".10"));
            var linhas = File.ReadAllLines(caminho);
            Assert.Equal("ciclo anterior", linhas[0]);
            Assert.Contains("PS3Backup.log.1", linhas[1]);
            Assert.EndsWith("] ciclo atual", linhas[2]);
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    [Fact]
    public void BloqueioDaCopiaAntigaNaoImpedeGravacaoENovaTentativa()
    {
        var pasta = Directory.CreateTempSubdirectory("PS3BackupLog-");
        try
        {
            var caminho = Path.Combine(pasta.FullName, "PS3Backup.log");
            using (File.Create(caminho + ".1"))
            using (var registro = RegistroBackup.TentarAbrir(caminho))
            {
                Assert.NotNull(registro);
                Console.WriteLine("ciclo com bloqueio");
                Assert.True(registro.Disponivel);
                Assert.True(File.Exists(caminho + ".1"));
            }

            using (var registro = RegistroBackup.TentarAbrir(caminho))
            {
                Assert.NotNull(registro);
                Console.WriteLine("ciclo sem bloqueio");
            }
            Assert.Equal(caminho, Assert.Single(pasta.GetFiles()).FullName);
            var texto = File.ReadAllText(caminho);
            Assert.Contains("[AVISO]", texto);
            Assert.Contains("ciclo com bloqueio", texto);
            Assert.Contains("ciclo sem bloqueio", texto);
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    [Fact]
    public void NaoRemoveRegistroAntigoQuandoOPrincipalEstaBloqueado()
    {
        var pasta = Directory.CreateTempSubdirectory("PS3BackupLog-");
        try
        {
            var caminho = Path.Combine(pasta.FullName, "PS3Backup.log");
            File.WriteAllText(caminho + ".1", "histórico");
            using var bloqueio = File.Create(caminho);
            using var registro = RegistroBackup.TentarAbrir(caminho);
            Assert.Null(registro);
            Assert.Equal("histórico", File.ReadAllText(caminho + ".1"));
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void RecriaLogCheioAoAbrirSemGuardarAnterior(int excedente)
    {
        var pasta = Directory.CreateTempSubdirectory("PS3BackupLog-");
        try
        {
            var caminho = Path.Combine(pasta.FullName, "PS3Backup.log");
            using (var antigo = File.Create(caminho))
                antigo.SetLength(100L * 1024 * 1024 + excedente);

            using (var registro = RegistroBackup.TentarAbrir(caminho))
            {
                Assert.NotNull(registro);
                Assert.Equal(0, new FileInfo(caminho).Length);
                Console.WriteLine("saída");
                Console.Error.WriteLine("erro");
            }
            using (var registro = RegistroBackup.TentarAbrir(caminho))
            {
                Assert.NotNull(registro);
                Console.WriteLine("segundo ciclo");
            }

            Assert.Equal(["saída", "erro", "segundo ciclo"], File.ReadLines(caminho).Select(l => l[26..]));
            Assert.Single(pasta.GetFiles());
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void RecriaDuranteOCicloNoLimiteEmBytesIncluindoHoraEAcentos(int excedente)
    {
        var pasta = Directory.CreateTempSubdirectory("PS3BackupLog-");
        try
        {
            const long limite = 100L * 1024 * 1024;
            const string mensagem = "ação";
            var bytes = 26 + System.Text.Encoding.UTF8.GetByteCount(mensagem + Environment.NewLine);
            var caminho = Path.Combine(pasta.FullName, "PS3Backup.log");
            using (var antigo = File.Create(caminho))
                antigo.SetLength(limite - 2 * bytes + excedente);

            using (var registro = RegistroBackup.TentarAbrir(caminho))
            {
                Assert.NotNull(registro);
                Console.WriteLine(mensagem);
                Assert.Equal(limite - bytes + excedente, new FileInfo(caminho).Length);
                Console.Error.WriteLine(mensagem + "\ncontinua");
                Assert.True(registro.Disponivel);
            }

            Assert.Single(pasta.GetFiles());
            Assert.Equal([mensagem, "continua"], File.ReadLines(caminho).Select(l => l[26..]));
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
    public void DestaquesPreservamTodasAsOcorrenciasSemTruncarOMotivo()
    {
        var resumo = new ResumoBackup();
        resumo.RegistrarFalha("Trophy", "HTTP 500", item: "NPWR00132_00");
        resumo.IniciarConferencia();
        resumo.RegistrarSave("00000006", @"D:\Save", @"D:\Save\Gran Turismo 6\BCJS37016-GAME6",
            new(SituacaoSave.Rejeitado, "O jogo ainda está gravando. " + new string('a', 400)));
        using var saida = new StringWriter();
        resumo.ExibirDestaques(saida);
        var linhas = saida.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, linhas.Length);
        Assert.StartsWith("[DESTAQUES]", linhas[0]);
        Assert.Contains("[Inicial] [FALHA] Trophy | NPWR00132_00 | HTTP 500", linhas[1]);
        Assert.Contains(@"[Conferência] [REJEITADA] Gran Turismo 6\BCJS37016-GAME6 | Perfil 00000006", linhas[2]);
        Assert.Contains("O jogo ainda está gravando.", linhas[2]);
        Assert.EndsWith(new string('a', 400), linhas[2]);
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
    public void BloqueioNaTrocaMantemLogAnteriorELimpaTemporario()
    {
        var pasta = Directory.CreateTempSubdirectory("PS3BackupLog-");
        try
        {
            const long tamanho = 100L * 1024 * 1024 - 1;
            var caminho = Path.Combine(pasta.FullName, "PS3Backup.log");
            using (var antigo = File.Create(caminho))
                antigo.SetLength(tamanho);

            using (var registro = RegistroBackup.TentarAbrir(caminho))
            using (File.Open(caminho, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                Assert.NotNull(registro);
                Console.WriteLine("troca bloqueada");
                Console.Error.WriteLine("o backup pode continuar");
                Assert.False(registro.Disponivel);
                Assert.Equal(tamanho, new FileInfo(caminho).Length);
                Assert.Single(pasta.GetFiles());
            }

            using (var registro = RegistroBackup.TentarAbrir(caminho))
            {
                Assert.NotNull(registro);
                Console.WriteLine("registro retomado");
                Assert.True(registro.Disponivel);
            }
            Assert.EndsWith("] registro retomado", Assert.Single(File.ReadLines(caminho)));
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
