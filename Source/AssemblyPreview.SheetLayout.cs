using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPreview
{
    private Rectangle sheetArea, sheetHeader, sheetStatus, angleLabel, markingLabel, scopeLabel;
    private int sheetToolbarTop, sheetLayersTop, sheetFooterTop;

    private int TextWidth(string text, Font font) => TextRenderer.MeasureText(text,font,Size.Empty,
        TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix).Width;

    private void PlaceTabs(int x,int y,int width,int height)
    {
        var font=this.UiFont(width<Px(200) ? Small : Body);
        showModel.Font=showSheet.Font=font;
        showModel.CurrentTab=!Flat;
        showSheet.CurrentTab=Flat;
        bool icons=width>=Px(236);
        showModel.Icon=icons ? Symbol.Assembly : Symbol.None;
        showSheet.Icon=icons ? Symbol.Drawing : Symbol.None;
        int gap=Px(2);
        int first=Math.Max(1,(width-gap+TextWidth(showModel.Text,font)-TextWidth(showSheet.Text,font))/2);
        showModel.SetBounds(x,y,first,height);
        showSheet.SetBounds(x+first+gap,y,Math.Max(1,width-first-gap),height);
    }

    private void LocateSheetTools()
    {
        bool flat=Flat, basis=flat && tool==Instrument.Base, fold=flat && CanShowBends;
        BackColor=flat ? Surface : Subtle;
        showDimensions.Visible=overallLayer.Visible=markingLayer.Visible=restoreAnnotations.Visible=flat;
        bendLayer.Visible=fold;
        foreach (var option in angleModes) option.Visible=fold;
        chamferLayer.Visible=flat && CanShowChamfers;
        ruler.Visible=rotateSheet.Visible=flat && !basis;
        datum.Visible=fold && !basis;
        nearestEdge.Visible=cancelEdge.Visible=basis;
        firstEdge.Visible=basis && sheet?.StartEdge!=null;
        lastEdge.Visible=basis && sheet?.EndEdge!=null;
        locate.Visible=flat && !basis && sheet?.HasLabel==true;
        fit.Visible=!flat || !basis && ViewMoved;
        if (expand.AccessibleName!=expand.Text)
        {
            expand.AccessibleName=expand.Text;
            fitHint.SetToolTip(expand,expand.Text);
        }
        if (!flat)
        {
            showModel.Icon=Symbol.None;
            LocateBendNotice(0,0);
            return;
        }
        SyncSheetTools();
        bool warning=sheet?.CurrentIssue!=null;
        bool tight=Height<Px(warning ? 398 : 330);
        bool small=tight || Height<Px(470) || Width<Px(400);
        var font=this.UiFont(small ? Small : Body);
        int h=Px(tight ? 24 : small ? 27 : 34), gap=Px(tight ? 2 : small ? 3 : 5);
        int margin=Px(Width<Px(260) ? 3 : small ? 6 : 12);
        int width=Math.Max(1,Width-2*margin);
        int row=h+gap;
        int band=h+gap*2;
        sheetFooterTop=Height-band;
        sheetLayersTop=sheetFooterTop-row*(fold ? 3 : 2)-gap*2;
        sheetToolbarTop=sheetLayersTop-band;
        int head=PlaceSheetHeader(margin,width,band,warning);
        int available=sheetToolbarTop-head;
        LocateBendNotice(sheetToolbarTop-Px(2),available-Px(tool==Instrument.None ? 60 : 72));
        int free=available-noticeHeight-Px(4);
        bool extra=tool!=Instrument.None || sheet?.Warning.Length>0 || sheet?.HasLabel==true;
        int caption=extra ? Px(Width>=Px(345) ? 39 : 49) : Px(21);
        int min=Px(extra ? 72 : 92);
        if (free<min+caption) caption=free>=min+Px(19) ? Px(19) : 0;
        sheetArea=new Rectangle(Px(6),head,Width-2*Px(6),Math.Max(0,free-caption));
        sheetStatus=new Rectangle(margin,sheetArea.Bottom,width,caption);
        int y=sheetToolbarTop+gap;
        if (basis) PlaceBaseBar(margin,y,width,h,font);
        else PlaceToolBar(margin,y,width,h,font,fold);
        PlaceLayerRows(margin,sheetLayersTop+gap,width,h,row,font,fold);
        PlaceSheetFooter(margin,sheetFooterTop+gap,width,h,font);
    }

    private int PlaceSheetHeader(int x,int width,int band,bool warning)
    {
        int spare=sheetToolbarTop-band-Px(warning ? 177 : 122);
        bool title=!captionBelow && spare>=Px(26);
        bool beside=title && width>=Px(477);
        int tabs=beside ? Px(238) : Math.Min(width,Px(400));
        int label=title ? Px(spare>=Px(47) ? 47 : 26) : 0;
        int head=beside ? Math.Max(band,label+Px(9)) : label+band;
        int height=Math.Min(Px(34),band-Px(4));
        int left=beside ? x+width-tabs : (Width-tabs)/2;
        int top=(beside ? head-height : head+label-height)/2;
        sheetHeader=title ? new Rectangle(x,(beside ? head-label : 0)/2,
            beside ? width-tabs-Px(12) : width,label) : Rectangle.Empty;
        PlaceTabs(left,top,tabs,height);
        return head+Px(3);
    }

    private void PlaceToolBar(int x,int y,int width,int h,Font font,bool fold)
    {
        int gap=Px(width<Px(310) ? 1 : 4);
        bool mark=sheet?.HasLabel==true;
        int count=2+(ViewMoved ? 1 : 0)+(mark ? 1 : 0)+(fold ? 1 : 0);
        int min=Math.Min(h+Px(5),(width-gap*(count-1))/count);
        int free=width-(min+gap)*count+gap;
        int Reserve(CommandButton button, Symbol icon)
        {
            button.Icon=icon;
            button.IconColor=Blue;
            button.CompactGlyph="";
            button.Font=font;
            int extra=Math.Max(0,button.GetPreferredSize(Size.Empty).Width-min);
            if (extra>free) return min;
            free-=extra;
            return min+extra;
        }
        string name=sheet?.DatumName ?? "Ближайший край";
        datum.AccessibleName="Выбрать базу по кромке. "+name;
        fitHint.SetToolTip(datum,datum.AccessibleName);
        datum.Text="База ▾";
        int measure=Reserve(ruler,Symbol.Ruler);
        int edge=fold ? Reserve(datum,Symbol.Datum) : 0;
        int rotate=Reserve(rotateSheet,Symbol.Rotate);
        int focus=mark ? Reserve(locate,Symbol.Target) : 0;
        if (fold)
        {
            string full="База · "+name+" ▾";
            int extra=TextWidth(full,font)-TextWidth(datum.Text,font);
            if (extra<=free && edge>min) {datum.Text=full;edge+=extra;free-=extra;}
        }
        int reset=ViewMoved ? Reserve(fit,Symbol.Fit) : 0;
        rotateSheet.SetBounds(x,y,rotate,h);
        ruler.SetBounds(rotateSheet.Right+gap,y,measure,h);
        if (fold) datum.SetBounds(ruler.Right+gap,y,edge,h);
        if (ViewMoved) fit.SetBounds(x+width-reset,y,reset,h);
        if (mark) locate.SetBounds((ViewMoved ? fit.Left-gap : x+width)-focus,y,focus,h);
    }

    private void PlaceBaseBar(int x,int y,int width,int h,Font font)
    {
        int cancel=Math.Min(h+Px(5),width/4);
        cancelEdge.Font=this.UiFont(Body);
        cancelEdge.SetBounds(x+width-cancel,y,cancel,h);
        var buttons=new[]{nearestEdge,firstEdge,lastEdge}.Where(b=>b==nearestEdge ||
            (b==firstEdge ? sheet?.StartEdge!=null : sheet?.EndEdge!=null)).ToArray();
        int available=width-cancel;
        bool compact=available<Px(262);
        foreach (var b in buttons)
        {
            b.Font=compact ? this.UiFont(Small) : font;
            string full=b==nearestEdge ? "Ближайший край" : b==firstEdge ? sheet!.StartName : sheet!.EndName;
            b.Text=full;
            if (compact && b==nearestEdge) b.Text=available<Px(188) ? "Авто" : "Ближний";
            if (available<Px(156) && b!=nearestEdge) b.Text=sheet!.HorizontalEdges ?
                (b==firstEdge ? "↑" : "↓") : (b==firstEdge ? "←" : "→");
            b.AccessibleName=full;
            fitHint.SetToolTip(b,full);
        }
        int total=buttons.Sum(b=>TextWidth(b.Text,b.Font)+Px(12));
        int extra=(available-total)/buttons.Length;
        foreach (var b in buttons)
        {
            int size=TextWidth(b.Text,b.Font)+Px(12)+extra;
            b.SetBounds(x,y,Math.Max(1,size-Px(1)),h);
            x+=size;
        }
    }

    private void PlaceLayerRows(int x,int y,int width,int h,int row,Font font,bool fold)
    {
        int gap=Px(width<Px(160) ? 1 : width<Px(320) ? 3 : 6);
        int label=width>=Px(410) ? Math.Min(Px(138),width/4) :
            width>=Px(235) ? Math.Min(Px(92),width/3) : Px(width<Px(160) ? 20 : 24);
        showDimensions.Font=font;
        showDimensions.CompactGlyph=label<TextWidth(showDimensions.Text,font)+Px(34) ? "" : null;
        showDimensions.SetBounds(x,y,label,h);
        int left=x+label+gap, available=width-label-gap;
        void LayerButton(CommandButton button,string title,string compact,Symbol symbol,int start,int length)
        {
            button.Font=font;
            button.Text=TextWidth(title,font)+Px(10)<=length ? title : compact;
            button.Icon=TextWidth(title,font)+Px(36)<=length ? symbol : Symbol.None;
            if (TextWidth(button.Text,font)+Px(9)>length) button.Icon=symbol;
            button.CompactGlyph=button.Icon==symbol && button.Text==compact ? "" : null;
            button.SetBounds(start,y,Math.Max(1,length),h);
        }
        int first=(available-gap)/2;
        LayerButton(overallLayer,"Габариты","Габар.",Symbol.Dimension,left,fold ? first : available);
        if (fold)
        {
            LayerButton(bendLayer,"До гибов","Гибы",Symbol.FoldOffset,left+first+gap,available-first-gap);
            y+=row;
            angleLabel=new Rectangle(x,y,label,h);
            int split=Px(1);
            string mode=available<Px(130) ? "≠90°" : available<Px(149) ? "Без 90°" : "Кроме 90°";
            angleModes[1].Text=mode;
            int middle=Math.Max(TextWidth(mode,font)+Px(10),available<Px(130) ? 0 : available*4/10);
            int side=Math.Max(1,(available-middle-2*split)/2);
            foreach (var b in angleModes) b.Font=font;
            angleModes[0].SetBounds(left,y,side,h);
            angleModes[1].SetBounds(left+side+split,y,Math.Max(1,available-2*(side+split)),h);
            angleModes[2].SetBounds(left+available-side,y,side,h);
        }
        else angleLabel=Rectangle.Empty;
        y+=row;
        markingLabel=new Rectangle(x,y,label,h);
        LayerButton(markingLayer,"Маркировка","Метка",Symbol.Marking,left,CanShowChamfers ? first : available);
        if (CanShowChamfers)
            LayerButton(chamferLayer,"Линии фасок","Фаски",Symbol.Chamfer,left+first+gap,available-first-gap);
    }

    private void PlaceSheetFooter(int x,int y,int width,int h,Font font)
    {
        expand.Font=restoreAnnotations.Font=font;
        restoreAnnotations.CompactGlyph="";
        int end=x+width;
        int button=Math.Min(expand.GetPreferredSize(Size.Empty).Width,width*2/3);
        int reset=restoreAnnotations.GetPreferredSize(Size.Empty).Width;
        if (button+reset>width) reset=Math.Min(width-button,h+Px(8));
        expand.SetBounds(end-button,y,button,h);
        restoreAnnotations.SetBounds(expand.Left-reset,y,reset,h);
        scopeLabel=new Rectangle(x,y,width-button-reset,h);
    }

    private const TextFormatFlags SheetText=TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
        TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;

    private void DrawSheetChrome(Graphics g)
    {
        using var surface=new SolidBrush(Subtle);
        g.FillRectangle(surface,1,sheetArea.Top,Width-2,sheetToolbarTop-sheetArea.Top);
        using var line=new Pen(Border);
        foreach (int y in new[] {sheetArea.Top,sheetToolbarTop,sheetLayersTop,sheetFooterTop})
            g.DrawLine(line,1,y,Width-2,y);

        if (!sheetHeader.IsEmpty && item!=null)
        {
            int size=Px(22), inset=size+Px(9);
            WorkshopIcons.Draw(g,Symbol.Sheets,new Rectangle(sheetHeader.X,
                sheetHeader.Y+(sheetHeader.Height-size)/2,size,size),Blue);
            bool details=sheetHeader.Height>=Px(44);
            var text=new Rectangle(sheetHeader.X+inset,sheetHeader.Y,sheetHeader.Width-inset,details ? Px(23) : sheetHeader.Height);
            TextRenderer.DrawText(g,item.DisplayName,this.UiFont(Strong),text,Ink,SheetText);
            if (details)
            {
                text.Y=text.Bottom;
                var detail=item.Marking;
                if ((item.ModelThickness ?? item.Spec.Thickness) is double t && t>0)
                    detail+=(detail.Length==0 ? "" : "  ·  ")+"Лист "+ProductMaterial.Mm(t)+" мм";
                TextRenderer.DrawText(g,detail,this.UiFont(Small),text,Muted,SheetText);
            }
        }
        void Label(Rectangle box,Symbol symbol,string title,Font font)
        {
            if (box.IsEmpty) return;
            int length=TextWidth(title,font);
            bool iconOnly=box.Width<length+Px(4);
            if (iconOnly || box.Width>=length+Px(34))
            {
                int d=Px(17);
                int left=box.X+(iconOnly ? (box.Width-d)/2 : Px(6));
                WorkshopIcons.Draw(g,symbol,new Rectangle(left,box.Y+(box.Height-d)/2,d,d),Muted);
                if (iconOnly) return;
                box.X+=Px(30);
                box.Width-=Px(30);
            }
            else {box.X+=Px(3);box.Width-=Px(3);}
            TextRenderer.DrawText(g,title,font,box,Muted,SheetText);
        }
        Label(angleLabel,Symbol.BendAngle,"Углы гиба",showDimensions.Font);
        Label(markingLabel,Symbol.Layers,"Разметка",showDimensions.Font);
        if (scopeLabel.Width>=TextWidth("Только предпросмотр",this.UiFont(Small))+Px(4))
            Label(scopeLabel,Symbol.Info,"Только предпросмотр",this.UiFont(Small));
    }

    private void DrawSheetCaption(Graphics g)
    {
        if (sheetStatus.Height<=0 || sheet==null) return;
        string? toolText=sheet.ToolCaption(tool);
        bool warning=toolText==null && sheet.Warning.Length>0;
        string summary=sheet.ReducedDimensions ?
            (Expanded ? "Для всех размеров увеличьте окно" : "Больше размеров · «Расширить»") :
            sheet.Datum!=null && !sheet.HasLabel ? "База · "+sheet.DatumName : sheet.Caption;
        var lines=(toolText ?? (warning ? sheet.Warning : summary)).Split('\n');
        var font=this.UiFont(Small);
        int n=Math.Min(lines.Length,Math.Max(1,sheetStatus.Height/TextRenderer.MeasureText("А",font).Height));
        var line=sheetStatus;
        line.Height/=n;
        for (int i=0;i<n;i++)
        {
            TextRenderer.DrawText(g,lines[i],font,line,warning ? Warning : Muted,SheetText|TextFormatFlags.HorizontalCenter);
            line.Y+=line.Height;
        }
    }
}
