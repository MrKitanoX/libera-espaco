using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiberaEspaco.Views.Controls;
using Xunit;

namespace LiberaEspaco.Tests;

public class RingGaugeTests
{
    [Theory]
    [InlineData(0, 100, 0)]
    [InlineData(46, 92, 0.5)]
    [InlineData(100, 100, 1)]
    [InlineData(130, 100, 1)]
    [InlineData(-5, 100, 0)]
    [InlineData(double.NaN, 100, 0)]
    [InlineData(10, 0, 0)]
    public void Parte_preenchida_fica_entre_0_e_1(double value, double max, double expected) => Assert.Equal(expected, RingGauge.Fraction(value, max), 6);

    [Fact]
    public void Arco_aberto_fica_centrado_no_topo()
    {
        Assert.Equal(0, RingGauge.StartAngle(360));
        Assert.Equal(-120, RingGauge.StartAngle(240));
    }

    [Theory]
    [InlineData(25, true, false)]
    [InlineData(75, true, true)]
    [InlineData(double.NaN, false, false)]
    public void Desenha_no_sentido_horario_a_partir_do_topo(double value, bool right, bool left)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var g = new RingGauge { Width = 100, Height = 100, Thickness = 10, Stroke = Brushes.Red, Value = value };
                g.Measure(new Size(100, 100));
                g.Arrange(new Rect(0, 0, 100, 100));
                g.UpdateLayout();
                var bmp = new RenderTargetBitmap(100, 100, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(g);
                // pontos no anel a 45° (direita, em cima) e a 225° (esquerda, embaixo)
                Assert.Equal(right, Painted(bmp, 82, 18));
                Assert.Equal(left, Painted(bmp, 18, 82));
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }

    private static bool Painted(BitmapSource bmp, int x, int y)
    {
        var px = new byte[4];
        bmp.CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0);
        return px[3] > 128;
    }
}
