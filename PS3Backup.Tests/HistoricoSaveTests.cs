using System.Text.Json;
using Xunit;

namespace PS3Backup.Tests;

public sealed class HistoricoSaveTests : IDisposable
{
    private const string Perfil = "00000006";
    private const string Primeira = "2026-12-29_15-00-00-000";
    private readonly DirectoryInfo _raiz = Directory.CreateTempSubdirectory("PS3BackupVersoes-");
    private string Jogo => Path.Combine(_raiz.FullName, "Jogo");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecuperaMigracaoInterrompidaAntesOuDepoisDeMoverOOriginal(bool movido)
    {
        var destino = Jogo + HistoricoSave.SufixoMigracao;
        Directory.CreateDirectory(destino);
        GravarControle(destino, [Primeira]);
        var origem = movido ? Path.Combine(destino, Primeira) : Jogo;
        Directory.CreateDirectory(origem);
        File.WriteAllText(Path.Combine(origem, "PARAM.SFO"), "anterior");

        var historico = new HistoricoSave(Jogo, Perfil);
        historico.MigrarSeNecessario();

        Assert.False(Directory.Exists(destino));
        Assert.Equal(Path.Combine(Jogo, Primeira), historico.Atual);
        Assert.Equal("anterior", File.ReadAllText(Path.Combine(historico.Atual, "PARAM.SFO")));
    }

    [Fact]
    public void ConcluiRotacaoInterrompidaSemApagarOutraVersao()
    {
        string[] nomes = [Primeira, "2026-12-29_15-05-00-000", "2026-12-29_15-10-00-000", "2026-12-29_15-15-00-000"];
        foreach (var nome in nomes.Skip(1))
            Directory.CreateDirectory(Path.Combine(Jogo, nome));
        GravarControle(Jogo, nomes);
        var historico = new HistoricoSave(Jogo, Perfil);
        historico.AplicarLimite();
        Assert.Equal(3, Directory.GetDirectories(Jogo).Length);
        Assert.Equal(Path.Combine(Jogo, nomes[^1]), historico.Atual);
        Assert.DoesNotContain(Primeira, File.ReadAllText(Path.Combine(Jogo, ".versoes.json")));
    }

    [Theory]
    [InlineData("../outra")]
    [InlineData("pasta-manual")]
    [InlineData("2026-12-29_15-00-00-000")]
    public void RecusaRotacaoComCaminhosInvalidosOuRepetidos(string nome)
    {
        Directory.CreateDirectory(Path.Combine(Jogo, Primeira));
        GravarControle(Jogo, [nome, Primeira]);
        Assert.Throws<InvalidDataException>(() => new HistoricoSave(Jogo, Perfil));
        Assert.True(Directory.Exists(Path.Combine(Jogo, Primeira)));
    }

    [Fact]
    public void PerfisDiferentesNaoCompartilhamRotacao()
    {
        Directory.CreateDirectory(Path.Combine(Jogo, Primeira));
        GravarControle(Jogo, [Primeira]);
        Assert.Throws<InvalidDataException>(() => new HistoricoSave(Jogo, "00000007"));
        Assert.True(Directory.Exists(Path.Combine(Jogo, Primeira)));
    }

    private static void GravarControle(string pasta, string[] nomes) =>
        File.WriteAllText(Path.Combine(pasta, ".versoes.json"),
            JsonSerializer.Serialize(new { Perfil, Jogo = "Jogo", Pastas = nomes }));

    public void Dispose() => _raiz.Delete(recursive: true);
}
