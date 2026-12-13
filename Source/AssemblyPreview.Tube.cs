using System;
using System.Linq;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPreview
{
    private readonly CommandButton afterTube = new("IGES");
    private readonly CommandButton diffTube = new("Изменения");
    private int tubeMode;
    private int TubeMode => item?.CanIges == true ? tubeMode : 0;
    private ExportResult? tubePicture;

    private bool HasTubeSizes => TubeMode!=0 && tubePicture?.TubeComparison.Length>0;
    private int TubeTextHeight => !HasTubeSizes ? this.Dp(38) :
        this.Dp((TubeMode==2 ? 86 : 67)+(Width<this.Dp(265) ? 20 : 0));
    private string TubeCaption => HasTubeSizes ?
        (TubeMode==2 ? "Красным показаны изменения\n" : "")+tubePicture!.TubeComparison : TubeMode switch
    {
        2 => "Красным показаны изменённые участки исходной поверхности",
        1 => tubePicture?.Warnings.FirstOrDefault() ?? (sheetOptions == 0 ?
            "Тело для IGES · без исключения операций" : string.Join(" · ", tubePicture!.Notes)),
        _ => "ПКМ — поворот · СКМ — сдвиг\nКолесо — масштаб"
    };

    private void SelectTube(int mode)
    {
        if (item?.CanIges != true) return;
        tubeMode = mode;
        mesh = mode == 0 ? (cache.TryGetValue(item, out var stored) ? stored : null) :
            mode == 1 ? tubePicture?.Solid : tubePicture?.Changes;
        SwitchPreview();
    }

    private void LocateTubeButtons()
    {
        afterTube.Visible = item?.CanIges == true;
        bool diff = item?.CanIges == true && (sheetOptions & ExportOptions.Tube) != 0;
        diffTube.Visible = diff;
        if (item?.CanIges != true) return;
        int width = Math.Min(Width - this.Dp(8), this.Dp(385));
        int x = (Width - width) / 2, top = Area.Top - this.Dp(35);
        int extra = diff ? Math.Min(this.Dp(116), width * 39 / 100) : 0;
        int first = (width - extra) * 55 / 100;
        int h = this.Dp(30), gap = this.Dp(2);
        showModel.Font = afterTube.Font = diffTube.Font = Width < this.Dp(300) ? Small : Body;
        showModel.Style = TubeMode == 0 ? CommandStyle.Accent : CommandStyle.Standard;
        afterTube.Style = TubeMode == 1 ? CommandStyle.Accent : CommandStyle.Standard;
        diffTube.Style = TubeMode == 2 ? CommandStyle.Accent : CommandStyle.Standard;
        diffTube.Text = Width < this.Dp(218) ? "Сравн." : "Изменения";
        showModel.SetBounds(x, top, first - gap, h);
        afterTube.SetBounds(x + first, top, width - extra - first, h);
        diffTube.SetBounds(x + width - extra + gap, top, Math.Max(1, extra - gap), h);
    }
}
