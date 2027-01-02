using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class SignatureFields : Panel
{
    internal static readonly string[] Labels={"Проверил","Техконтроль","Нормоконтроль","Утвердил"};
    private readonly ComboBox[] choices=Labels.Select(_=>Choice()).ToArray();
    private readonly Label[] names=Labels.Select(title=>Caption(title,Small,Muted)).ToArray();
    private readonly InputField[] fields=new InputField[Labels.Length];
    private readonly Label heading=Caption("Подписи",Strong);
    private readonly CommandButton reset=new("Сбросить",style:CommandStyle.Quiet)
        { Icon=Symbol.Restart,IconColor=Blue,AccessibleName="Сбросить подписи" };
    internal string?[] Values=>choices.Select(c=>c.SelectedIndex>0 ? c.SelectedItem as string : null).ToArray();

    internal SignatureFields()
    {
        Margin=Padding.Empty;
        Dock=DockStyle.Fill;
        AccessibleName="Подписи основной надписи";
        heading.Dock=DockStyle.None;
        Controls.Add(heading);
        for (int i=0;i<choices.Length;i++)
        {
            names[i].Dock=DockStyle.None;
            fields[i]=new InputField(choices[i],Labels[i]) { Dock=DockStyle.None,TabIndex=i };
            Controls.Add(names[i]);
            Controls.Add(fields[i]);
            choices[i].SelectedIndexChanged+=(_,_)=>UpdateCount();
        }
        reset.TabIndex=choices.Length;
        reset.Click+=(_,_)=>{
            foreach (var choice in choices) choice.SelectedIndex=0;
            choices[0].Focus();
        };
        Controls.Add(reset);
        Layout+=(_,_)=>Arrange();
    }

    private void Arrange()
    {
        int D(int n)=>this.Dp(n);
        int width=ClientSize.Width;
        int top=D(40);
        reset.Size=reset.GetPreferredSize(Size.Empty);
        reset.Location=new Point(width-reset.Width,(top-reset.Height)/2);
        heading.SetBounds(0,0,Math.Max(0,reset.Left),top);
        bool rows=Height>=D(196);
        int gap=D(10),half=(width-gap)/2;
        for (int i=0;i<choices.Length;i++)
        {
            int x=i%2*(half+gap);
            int y=top+(i/2)*D(56);
            names[i].Font=this.UiFont(rows ? Body : Small);
            if (rows)
            {
                int stride=(Height-top)/4;
                y=top+i*stride+(stride-D(32))/2;
                names[i].SetBounds(0,y,D(140),D(32));
                fields[i].SetBounds(D(140),y,width-D(140),D(32));
            }
            else
            {
                names[i].SetBounds(x,y,half,D(24));
                fields[i].SetBounds(x,y+D(24),half,D(32));
            }
        }
    }

    internal void Bind(IReadOnlyCollection<string> people,InputField? author=null)
    {
        const string skip="Не заполнять";
        var measure=ChoicePopup.SharedTextWidth(people.Append(skip));
        void Fit(InputField field)
        {
            field.MeasureListText=measure;
            field.KeepValueEnd=true;
        }
        if (author!=null) Fit(author);
        var previous=Values;
        for (int i=0;i<choices.Length;i++)
        {
            Fit(fields[i]);
            var choice=choices[i];
            choice.BeginUpdate();
            try
            {
                choice.Items.Clear();
                choice.Items.Add(skip);
                foreach (string name in people) choice.Items.Add(name);
                choice.SelectedIndex=previous[i] is string value && choice.Items.Contains(value) ?
                    choice.Items.IndexOf(value) : 0;
                choice.Enabled=people.Count>0;
            }
            finally { choice.EndUpdate(); }
        }
        UpdateCount();
    }

    private void UpdateCount()
    {
        int count=choices.Count(c=>c.SelectedIndex>0);
        reset.Enabled=count!=0;
        SetLiveText(heading,count==0 ? "Подписи" : $"Подписи · {count} из {choices.Length}");
    }
}
