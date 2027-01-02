using Xunit;

namespace PS3Backup.Tests;

public class RitmoListagensTests
{
    private static readonly TimeSpan Rapida = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Normal = TimeSpan.FromMilliseconds(1500);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ListagemLentaImpoeRecuoMesmoSemIndiceOuDepoisDeDownload(bool aposDownload)
    {
        var ritmo = new RitmoListagens(1500);
        if (aposDownload)
        {
            ritmo.IniciarIncremental();
            ritmo.RegistrarResposta(Rapida);
            ritmo.DesativarAceleracao();
        }

        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(499));
        Assert.Equal(Normal, ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(500), conexaoInicial: !aposDownload);
        Assert.False(ritmo.ConfirmandoConexao);
        Assert.Equal(TimeSpan.FromSeconds(3), ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.RegistrarResposta(Rapida);
        Assert.Equal(TimeSpan.FromSeconds(3), ritmo.EsperaRestante(TimeSpan.Zero));
    }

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

    [Theory]
    [InlineData(1, 649)]
    [InlineData(50, 600)]
    [InlineData(80, 600)]
    [InlineData(90, 630)]
    [InlineData(100, 700)]
    public void ReduzPausaSomenteComSeisRespostasRapidasSemRajadas(int ms, int pausa)
    {
        var ritmo = new RitmoListagens(1500);
        var duracao = TimeSpan.FromMilliseconds(ms);
        ritmo.IniciarIncremental();
        for (int i = 0; i < 5; i++)
        {
            ritmo.RegistrarResposta(duracao);
            Assert.True(ritmo.EsperaRestante(TimeSpan.Zero) >= TimeSpan.FromMilliseconds(700));
        }

        ritmo.RegistrarResposta(duracao);
        var espera = ritmo.EsperaRestante(TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromMilliseconds(pausa), espera);
        Assert.True(duracao + espera >= TimeSpan.FromMilliseconds(650));
        Assert.True(espera >= duracao * 7);
        Assert.Equal(espera - TimeSpan.FromMilliseconds(30), ritmo.EsperaRestante(TimeSpan.FromMilliseconds(30)));
        Assert.Equal(TimeSpan.Zero, ritmo.EsperaRestante(TimeSpan.FromSeconds(1)));
    }

    [Theory]
    [InlineData(1, 599)]
    [InlineData(50, 550)]
    [InlineData(70, 550)]
    [InlineData(80, 560)]
    [InlineData(90, 630)]
    [InlineData(100, 700)]
    public void ExigeDezRespostasEConservaDescansoProporcional(int duracaoMs, int esperaMs)
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        var resposta = TimeSpan.FromMilliseconds(duracaoMs);
        for (int i = 0; i < 9; i++)
        {
            ritmo.RegistrarResposta(resposta);
            Assert.True(ritmo.EsperaRestante(TimeSpan.Zero) >= TimeSpan.FromMilliseconds(600));
        }

        ritmo.RegistrarResposta(resposta);
        var pausa = ritmo.EsperaRestante(TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromMilliseconds(esperaMs), pausa);
        Assert.True(pausa + resposta >= TimeSpan.FromMilliseconds(600));
        Assert.True(pausa >= resposta * 7);
        Assert.Equal(pausa - Rapida, ritmo.EsperaRestante(Rapida));
        Assert.Equal(TimeSpan.Zero, ritmo.EsperaRestante(TimeSpan.FromSeconds(1)));
    }

    [Theory]
    [InlineData(50, 550)]
    [InlineData(65, 535)]
    [InlineData(70, 530)]
    [InlineData(75, 525)]
    [InlineData(80, 560)]
    [InlineData(100, 700)]
    public void RemoveSoAFolgaDepoisDeDozeRespostasRapidas(int ms, int repouso)
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        var duracao = TimeSpan.FromMilliseconds(ms);
        for (int i = 0; i < 11; i++)
            ritmo.RegistrarResposta(duracao);
        Assert.True(ritmo.EsperaRestante(TimeSpan.Zero) >= TimeSpan.FromMilliseconds(550));
        ritmo.RegistrarResposta(duracao);
        var pausa = ritmo.EsperaRestante(TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromMilliseconds(repouso), pausa);
        Assert.True(duracao + pausa >= TimeSpan.FromMilliseconds(600));
        Assert.True(pausa >= duracao * 7);
    }

    [Theory]
    [InlineData(125, 600)]
    [InlineData(130, 600)]
    [InlineData(131, 700)]
    public void RecuperacaoParcialExigePicoPequenoETresLeiturasRapidas(int pico, int esperado)
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        var rapida = TimeSpan.FromMilliseconds(70);
        for (int i = 0; i < 12; i++)
            ritmo.RegistrarResposta(rapida);
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(pico));
        Assert.Equal(TimeSpan.FromMilliseconds(1000 - pico), ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.RegistrarResposta(rapida);
        ritmo.RegistrarResposta(rapida);
        Assert.Equal(TimeSpan.FromMilliseconds(700), ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.RegistrarResposta(rapida);
        Assert.Equal(TimeSpan.FromMilliseconds(esperado), ritmo.EsperaRestante(TimeSpan.Zero));
    }

    [Fact]
    public void PequenaOscilacaoAumentaPausaImediatamenteMasPreservaHistoricoEstavel()
    {
        var ritmo = new RitmoListagens(1500);
        var resposta = TimeSpan.FromMilliseconds(70);
        ritmo.IniciarIncremental();
        for (int i = 0; i < 12; i++)
            ritmo.RegistrarResposta(resposta);
        Assert.Equal(TimeSpan.FromMilliseconds(530), ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(101));
        Assert.Equal(TimeSpan.FromMilliseconds(707), ritmo.EsperaRestante(TimeSpan.Zero));
        for (int i = 1; i <= 10; i++)
        {
            ritmo.RegistrarResposta(resposta);
            Assert.Equal(TimeSpan.FromMilliseconds(i < 3 ? 550 : 530), ritmo.EsperaRestante(TimeSpan.Zero));
        }
    }

    [Fact]
    public void PicoModeradoPermiteRetomarEtapaIntermediariaMasLentidaoExigeNovoAquecimento()
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        for (int i = 0; i < 12; i++)
            ritmo.RegistrarResposta(Rapida);

        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(135));
        Assert.Equal(TimeSpan.FromMilliseconds(865), ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.RegistrarResposta(Rapida);
        Assert.Equal(TimeSpan.FromMilliseconds(700), ritmo.EsperaRestante(TimeSpan.Zero));

        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(181));
        Assert.Equal(Normal, ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.RegistrarResposta(Rapida);
        ritmo.RegistrarResposta(Rapida);
        Assert.Equal(TimeSpan.FromMilliseconds(900), ritmo.EsperaRestante(TimeSpan.Zero));
    }

    [Theory]
    [InlineData(151, 100, 100)]
    [InlineData(165, 105, 100)]
    [InlineData(180, 100, 105)]
    public void NaoAntecipaRetomadaComRespostaLentaOuRecuperacaoIncompleta(int pico, int primeira, int segunda)
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        for (int i = 0; i < 12; i++)
            ritmo.RegistrarResposta(Rapida);
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(pico));
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(primeira));
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(segunda));
        Assert.Equal(TimeSpan.FromMilliseconds(1000 - segunda), ritmo.EsperaRestante(TimeSpan.Zero));
    }

    [Fact]
    public void RetomadaMaisRapidaExigeSeisRespostasEstaveisDepoisDeUmPico()
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        for (int i = 0; i < 12; i++)
            ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(90));
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(140));
        Assert.Equal(TimeSpan.FromMilliseconds(860), ritmo.EsperaRestante(TimeSpan.Zero));
        for (int i = 0; i < 5; i++)
        {
            ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(90));
            Assert.Equal(TimeSpan.FromMilliseconds(700), ritmo.EsperaRestante(TimeSpan.Zero));
        }
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(70));
        Assert.Equal(TimeSpan.FromMilliseconds(550), ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.RegistrarResposta(Rapida);
        Assert.Equal(TimeSpan.FromMilliseconds(700), ritmo.EsperaRestante(TimeSpan.Zero));
    }

    [Fact]
    public void MediaAltaBloqueiaARecuperacaoMesmoComDuasRespostasRapidas()
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        for (int i = 0; i < 10; i++)
            ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(120));
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(70));
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(70));
        Assert.Equal(TimeSpan.FromMilliseconds(700), ritmo.EsperaRestante(TimeSpan.Zero));
    }

    [Theory]
    [InlineData(120, 840)]
    [InlineData(121, 879)]
    [InlineData(150, 850)]
    [InlineData(181, 1500)]
    [InlineData(500, 3000)]
    public void NuncaUsaMediaParaEncurtarPausaDaPropriaRespostaLenta(int ms, int espera)
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        for (int i = 0; i < 12; i++)
            ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(60));
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(ms));
        Assert.Equal(TimeSpan.FromMilliseconds(espera), ritmo.EsperaRestante(TimeSpan.Zero));
    }

    [Fact]
    public void RedeRapidaSemIndiceOuComPicosRecorrentesNaoEntraNaEtapaDe650Ms()
    {
        var ritmo = new RitmoListagens(1500);
        var curta = TimeSpan.FromMilliseconds(50);
        for (int i = 0; i < 12; i++)
        {
            ritmo.RegistrarResposta(curta);
            Assert.Equal(Normal, ritmo.EsperaRestante(TimeSpan.Zero));
        }

        ritmo.IniciarIncremental();
        for (int i = 1; i <= 60; i++)
        {
            ritmo.RegistrarResposta(i % 4 == 0 ? TimeSpan.FromMilliseconds(135) : curta);
            Assert.True(ritmo.EsperaRestante(TimeSpan.Zero) >= TimeSpan.FromMilliseconds(700));
        }
    }

    [Fact]
    public void PicosFrequentesBloqueiamRetomadaMesmoComMediaBaixa()
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        for (int i = 0; i < 30; i++)
        {
            var resposta = TimeSpan.FromMilliseconds(i % 2 == 0 ? 135 : 60);
            ritmo.RegistrarResposta(resposta);
            Assert.True(resposta + ritmo.EsperaRestante(TimeSpan.Zero) >= TimeSpan.FromSeconds(1));
        }
    }

    [Fact]
    public void PequenasOscilacoesPeriodicasRespeitamOLimiteDeCadaResposta()
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        for (int i = 1; i <= 60; i++)
        {
            var resposta = TimeSpan.FromMilliseconds(i % 6 == 0 ? 101 : 50);
            ritmo.RegistrarResposta(resposta);
            var pausa = ritmo.EsperaRestante(TimeSpan.Zero);
            Assert.True(pausa >= resposta * 7);
            Assert.True(pausa + resposta >= TimeSpan.FromMilliseconds(600));
            if (i >= 12)
                Assert.Equal(TimeSpan.FromMilliseconds(i % 6 == 0 ? 707 : 550), pausa);
        }
    }

    [Fact]
    public void SemAmostraCompletaUmaOscilacaoReiniciaContagem()
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        var duracao = TimeSpan.FromMilliseconds(75);
        for (int i = 0; i < 6; i++)
            ritmo.RegistrarResposta(duracao);
        Assert.Equal(TimeSpan.FromMilliseconds(600), ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(101));
        Assert.Equal(TimeSpan.FromMilliseconds(707), ritmo.EsperaRestante(TimeSpan.Zero));
        for (int i = 0; i < 4; i++)
        {
            ritmo.RegistrarResposta(duracao);
            Assert.Equal(TimeSpan.FromMilliseconds(700), ritmo.EsperaRestante(TimeSpan.Zero));
        }
        ritmo.RegistrarResposta(duracao);
        Assert.Equal(TimeSpan.FromMilliseconds(525), ritmo.EsperaRestante(TimeSpan.Zero));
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
    [InlineData(500)]
    [InlineData(1119)]
    [InlineData(1499)]
    public void PrimeiraConexaoLentaSoRetomaDepoisDeTresConfirmacoesEAquecimento(int inicial)
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(inicial), conexaoInicial: true);
        foreach (var ms in new[] { 71, 65, 72 })
        {
            Assert.Equal(TimeSpan.FromSeconds(3), ritmo.EsperaRestante(TimeSpan.Zero));
            ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(ms));
        }
        Assert.Equal(Normal, ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.RegistrarResposta(Rapida);
        Assert.Equal(Normal, ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.RegistrarResposta(Rapida);
        Assert.Equal(TimeSpan.FromMilliseconds(900), ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(500));
        for (int i = 0; i < 15; i++)
            ritmo.RegistrarResposta(Rapida);
        Assert.Equal(TimeSpan.FromSeconds(3), ritmo.EsperaRestante(TimeSpan.Zero));
    }

    [Theory]
    [InlineData(1500, true, 60)]
    [InlineData(7000, true, 60)]
    [InlineData(1119, false, 60)]
    [InlineData(1119, true, 101)]
    [InlineData(1119, true, 500)]
    public void MantemRecuoSeNaoForAConexaoInicialOuHouverNovoSinalDeLentidao(int inicial, bool primeira, int outra)
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(inicial), conexaoInicial: primeira);
        ritmo.RegistrarResposta(Rapida);
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(outra));
        for (int i = 0; i < 15; i++)
            ritmo.RegistrarResposta(Rapida);
        Assert.Equal(TimeSpan.FromSeconds(3), ritmo.EsperaRestante(TimeSpan.Zero));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ErroOuDownloadInterrompeConfirmacoesDepoisDaConexaoLenta(bool erro)
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(1119), conexaoInicial: true);
        ritmo.RegistrarResposta(Rapida);
        if (erro)
            ritmo.Recuar();
        else
            ritmo.DesativarAceleracao();
        for (int i = 0; i < 15; i++)
            ritmo.RegistrarResposta(Rapida);
        Assert.Equal(TimeSpan.FromSeconds(3), ritmo.EsperaRestante(TimeSpan.Zero));
    }

    [Theory]
    [InlineData("lenta", 3000)]
    [InlineData("erro", 3000)]
    [InlineData("download", 1500)]
    public void NaoRetomaAceleracaoDepoisDeLentidaoErroOuDownload(string evento, int ms)
    {
        var ritmo = new RitmoListagens(1500);
        ritmo.IniciarIncremental();
        for (int i = 0; i < 10; i++)
            ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(70));
        switch (evento)
        {
            case "lenta": ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(500)); break;
            case "erro": ritmo.Recuar(); break;
            case "download": ritmo.DesativarAceleracao(); break;
        }
        for (int i = 0; i < 10; i++)
            ritmo.RegistrarResposta(TimeSpan.FromMilliseconds(70));
        Assert.Equal(TimeSpan.FromMilliseconds(ms), ritmo.EsperaRestante(TimeSpan.Zero));
        ritmo.DesativarAceleracao();
        Assert.Equal(TimeSpan.FromMilliseconds(ms), ritmo.EsperaRestante(TimeSpan.Zero));
    }
}
