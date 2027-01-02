using Xunit;

namespace PS3Backup.Tests;

public sealed class GuiasRestauracaoTests : IDisposable
{
    private static readonly Uri Endereco = new("http://192.168.18.108:8080/");
    private readonly DirectoryInfo _pasta = Directory.CreateTempSubdirectory("PS3BackupGuias-");
    private string Arquivo => Path.Combine(_pasta.FullName, GuiasRestauracao.Nome);

    [Fact]
    public void UsaONomeOriginalEOHostSemReaproveitarAPortaHttp()
    {
        var origem = new Uri(Endereco, "/dev_hdd0/home/00000007/savedata/MEU%20JOGO/");
        var texto = GuiasRestauracao.Save(origem, "00000007");
        Assert.Contains("/dev_hdd0/home/00000007/savedata/MEU JOGO/", texto);
        Assert.Contains(@"PS3\SAVEDATA\MEU JOGO\PARAM.SFO", texto);
        Assert.Contains(Endereco.Host, texto);
        Assert.DoesNotContain(":8080", texto);
        Assert.Contains("21 por padrão", texto);
        Assert.Contains("Binário", texto);
        Assert.Contains("Protegido", texto);
        Assert.Contains("Quarentena", texto);
        Assert.Contains("DIAGNOSTICO.txt", texto);
        Assert.Contains("DD_MM_AAAA - HH_MM_SS", texto);
        Assert.DoesNotContain("milissegundo", texto);
    }

    [Fact]
    public void IgnoraGuiaDeTrofeusSemIdDePerfil()
    {
        const string guia = "PS3Backup | Guia de restauração | Trophy\n\n\nTrophy\\  ->  /dev_hdd0/home/trophy/";
        File.WriteAllText(Arquivo, guia);
        Assert.Null(GuiasRestauracao.PerfilTrofeusAnterior(_pasta.FullName));
    }

    [Fact]
    public void ReorganizacaoLocalMantemDestinoOriginalMesmoComNomeSanitizado()
    {
        var local = _pasta.CreateSubdirectory("MEUJOGO").FullName;
        var url = new Uri(Endereco, "/dev_hdd0/home/00000006/savedata/MEU%3AJOGO/");
        GuiasRestauracao.Gravar(local, GuiasRestauracao.Save(url, "00000006"));
        var novo = new Uri("http://192.168.18.110");
        var texto = GuiasRestauracao.SaveLocal(novo, "00000006", local);
        Assert.Contains("/dev_hdd0/home/00000006/savedata/MEU:JOGO/", texto);
        Assert.Contains(novo.Host, texto);
        Assert.DoesNotContain(Endereco.Host, texto);
    }

    [Fact]
    public void ListaTodosOsArquivosDoWebManComDestinoExato()
    {
        var texto = GuiasRestauracao.WebMan(Endereco, ["/dev_hdd0/tmp/wm_config.bin", "/dev_hdd0/xmlhost/meu%20arquivo.xml"]);
        Assert.Contains(@"WebMan\wm_config.bin  ->  /dev_hdd0/tmp/wm_config.bin", texto);
        Assert.Contains(@"WebMan\meu arquivo.xml  ->  /dev_hdd0/xmlhost/meu arquivo.xml", texto);
    }

    [Fact]
    public void AtualizaOEnderecoSemRegravarQuandoNadaMuda()
    {
        var original = GuiasRestauracao.Trofeus(Endereco, ["00000006"]);
        GuiasRestauracao.Gravar(_pasta.FullName, original);
        var anterior = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Arquivo, anterior);
        GuiasRestauracao.Gravar(_pasta.FullName, original);
        Assert.Equal(anterior, File.GetLastWriteTimeUtc(Arquivo));
        var atualizado = GuiasRestauracao.Trofeus(new Uri("http://192.168.18.109/"), ["00000006"]);
        GuiasRestauracao.Gravar(_pasta.FullName, atualizado);
        Assert.Equal(atualizado, File.ReadAllText(Arquivo));
        Assert.Empty(_pasta.GetFiles("*.tmp"));
    }

    [Fact]
    public void PreservaMarcadorQuandoHaNotasPessoaisOuGuiaParticular()
    {
        var marcador = Path.Combine(_pasta.FullName, "path.txt");
        var destino = PersonalizacaoXmb.Menu;
        var guia = GuiasRestauracao.MenuXmb(Endereco);
        File.WriteAllText(marcador, destino);
        File.WriteAllText(Arquivo, "Guia particular");
        GuiasRestauracao.Gravar(_pasta.FullName, guia, destino);
        Assert.Equal(destino, File.ReadAllText(marcador));
        Assert.Equal("Guia particular", File.ReadAllText(Arquivo));

        File.Delete(Arquivo);
        var notas = destino + "\nMinhas anotações";
        File.WriteAllText(marcador, notas);
        GuiasRestauracao.Gravar(_pasta.FullName, guia, destino);
        Assert.Equal(notas, File.ReadAllText(marcador));
        Assert.Equal(guia, File.ReadAllText(Arquivo));

        // Retoma uma conversão interrompida após publicar o guia.
        File.WriteAllText(marcador, destino);
        GuiasRestauracao.Gravar(_pasta.FullName, guia, destino);
        Assert.False(File.Exists(marcador));
    }

    [Fact]
    public void PreservaTextoParticularComMesmoNome()
    {
        File.WriteAllText(Arquivo, "Minhas anotações");
        GuiasRestauracao.Gravar(_pasta.FullName, GuiasRestauracao.Trofeus(Endereco, ["00000006"]));
        Assert.Equal("Minhas anotações", File.ReadAllText(Arquivo));
        Assert.False(GuiasRestauracao.EhGuiaDeSave(Arquivo));
    }

    public void Dispose() => _pasta.Delete(recursive: true);
}
