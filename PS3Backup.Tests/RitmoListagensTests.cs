using Xunit;

namespace PS3Backup.Tests;

public class RitmoListagensTests
{
    private static readonly TimeSpan Rapida = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Normal = TimeSpan.FromMilliseconds(1500);

    [Fact]
    public void SoAceleraComIndiceEDuasListagensEstaveisSeguidas()
    {
        var ritmo = new RitmoListagens(1500);
        for (int i = 0; i < 5; i++)
            ritmo.RegistrarResposta(Rapida);
        Assert.Equal(Normal, ritmo.EsperaRestante(TimeSpan.Zero));

        ritmo.IniciarIncremental();
        ritmo.RegistrarResposta(Rapida);
        Assert.Equal(Normal, ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.RegistrarResposta(Rapida);
        Assert.Equal(TimeSpan.FromMilliseconds(900), ritmo.EsperaRestante(TimeSpan.Zero));

        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(200));
        ritmo.RegistrarResposta(Rapida);
        Assert.Equal(Normal, ritmo.EsperaRestante(TimeSpan.Zero));
    }

    [Theory]
    [InlineData(1, 0, 749)]
    [InlineData(90, 25, 700)]
    [InlineData(180, 100, 850)]
    [InlineData(100, 2000, 700)]
    public void IncluiOTrabalhoLocalSemPermitirRajadas(int duracaoMs, int trabalhoMs, int pausaMs)
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        var resposta = TimeSpan.FromMilliseconds(duracaoMs);
        var trabalho = TimeSpan.FromMilliseconds(trabalhoMs);
        for (int i = 0; i < 3; i++)
            ritmo.RegistrarResposta(resposta);
        var espera = ritmo.EsperaRestante(trabalho);

        Assert.Equal(TimeSpan.FromMilliseconds(Math.Max(0, pausaMs - trabalhoMs)), espera);
        Assert.True(resposta + trabalho + espera >= TimeSpan.FromMilliseconds(750));
        Assert.True(trabalho + espera >= TimeSpan.FromMilliseconds(700));
        ritmo.RegistrarResposta(resposta);
        Assert.Equal(TimeSpan.FromMilliseconds(pausaMs), ritmo.EsperaRestante(TimeSpan.Zero));
    }

    [Theory]
    [InlineData(1, 749)]
    [InlineData(50, 700)]
    [InlineData(90, 700)]
    [InlineData(100, 700)]
    [InlineData(105, 735)]
    [InlineData(120, 840)]
    public void ReduzAEsperaSomenteAposTresListagensEstaveis(int duracaoMs, int pausaMs)
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        var duracao = TimeSpan.FromMilliseconds(duracaoMs);
        for (int i = 0; i < 2; i++)
            ritmo.RegistrarResposta(duracao);

        Assert.Equal(TimeSpan.FromMilliseconds(1000 - duracaoMs), ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.RegistrarResposta(duracao);
        var espera = ritmo.EsperaRestante(TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromMilliseconds(pausaMs), espera);
        Assert.True(duracao + espera >= TimeSpan.FromMilliseconds(750));
        Assert.True(espera >= duracao * 7);
        Assert.Equal(TimeSpan.Zero, ritmo.EsperaRestante(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void AoOscilarExigeNovaSequenciaAntesDeAcelerarOutraVez()
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        for (int i = 0; i < 6; i++)
            ritmo.RegistrarResposta(Rapida);

        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(121));
        Assert.Equal(TimeSpan.FromMilliseconds(879), ritmo.EsperaRestante(TimeSpan.Zero));
        for (int i = 0; i < 2; i++)
        {
            ritmo.RegistrarResposta(Rapida);
            Assert.Equal(TimeSpan.FromMilliseconds(900), ritmo.EsperaRestante(TimeSpan.Zero));
        }
        ritmo.RegistrarResposta(Rapida);
        Assert.Equal(TimeSpan.FromMilliseconds(700), ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(181));
        Assert.Equal(Normal, ritmo.EsperaRestante(TimeSpan.Zero));
    }

    [Theory]
    [InlineData(121, 879)]
    [InlineData(180, 850)]
    [InlineData(181, 1500)]
    [InlineData(499, 1500)]
    public void SemEstabilidadeMantemOMaiorDescanso(int duracaoMs, int pausaMs)
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        var duracao = TimeSpan.FromMilliseconds(duracaoMs);
        for (int i = 1; i <= 10; i++)
        {
            ritmo.RegistrarResposta(duracao);
            Assert.Equal(i < 3 ? Normal : TimeSpan.FromMilliseconds(pausaMs), ritmo.EsperaRestante(TimeSpan.Zero));
        }
    }

    [Fact]
    public void RespostasAlternadasNoLimiteNaoAtivamAEtapaMaisRapida()
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        for (int i = 0; i < 20; i++)
        {
            var duracao = TimeSpan.FromMilliseconds(120 + i % 2);
            ritmo.RegistrarResposta(duracao);
            Assert.True(duracao + ritmo.EsperaRestante(TimeSpan.Zero) >= TimeSpan.FromSeconds(1));
        }
    }

    [Theory]
    [InlineData("lenta", 3000)]
    [InlineData("erro", 3000)]
    [InlineData("download", 1500)]
    public void NaoRetomaAceleracaoDepoisDeLentidaoErroOuDownload(string evento, int ms)
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        for (int i = 0; i < 6; i++)
            ritmo.RegistrarResposta(Rapida);
        switch (evento)
        {
            case "lenta": ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(500)); break;
            case "erro": ritmo.Recuar(); break;
            case "download": ritmo.DesativarAceleracao(); break;
        }
        for (int i = 0; i < 5; i++)
            ritmo.RegistrarResposta(Rapida);
        Assert.Equal(TimeSpan.FromMilliseconds(ms), ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.DesativarAceleracao();
        Assert.Equal(TimeSpan.FromMilliseconds(ms), ritmo.EsperaRestante(TimeSpan.Zero));
    }
}
