// SPDX-License-Identifier: GPL-2.0-or-later
using System.Drawing;
using System.Windows.Forms;

namespace TJ.RemoteAccess.UI;

// Shared WinForms visual vocabulary. Do not replace the operating system
// high-contrast palette, focus cues, keyboard navigation or disabled state.
internal static class DesktopUi
{
    internal static Color Surface => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(245,247,250);
    internal static Color Panel => SystemColors.Window;
    internal static Color Ink => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(28,43,63);
    internal static Color Muted => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(73,86,103);
    internal static Color Accent => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(35,86,157);
    internal static Color Good => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(23,105,65);
    internal static Color Warning => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(145,75,10);
    internal static Color Error => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(167,42,50);
    private static readonly Font BaseFont = new("Segoe UI",9.5f);
    private static readonly Font TitleFont = new("Segoe UI",13f,FontStyle.Bold);
    private static readonly Font SectionFont = new("Segoe UI",10f,FontStyle.Bold);
    private static readonly Font MonoFont = new("Consolas",10f);
    internal static int Px(Control c,int logical) => Math.Max(1,(int)Math.Ceiling(logical*c.DeviceDpi/96.0));
    internal static void FormStyle(Form form)
    {
        form.AutoScaleMode=AutoScaleMode.Dpi;
        form.AutoScaleDimensions=new SizeF(96,96);
        form.Font=BaseFont;form.BackColor=Surface;form.ForeColor=Ink;
    }
    internal static Label Heading(string text,bool large=false) => new()
    {
        Text=text,AutoSize=true,Font=large?TitleFont:SectionFont,
        ForeColor=Ink,Margin=new Padding(4,8,12,6)
    };
    internal static void Emphasize(Label label,Color color)
    {
        label.Font=SectionFont;label.ForeColor=color;
    }
    internal static void Action(Button b,bool primary=false)
    {
        b.AutoSize=true;b.AutoSizeMode=AutoSizeMode.GrowAndShrink;
        b.MinimumSize=new Size(0,32);
        b.Padding=new Padding(7,3,7,3);
        b.Margin=new Padding(3);
        b.AccessibleName=b.Text.Replace("&","");
        // Keep native high contrast and normal keyboard focus behavior.
        if(primary && !SystemInformation.HighContrast)
        {
            b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.BorderColor=Accent;
            b.BackColor=Accent;b.ForeColor=Color.White;b.UseVisualStyleBackColor=false;
        }
    }
    internal static FlowLayoutPanel Actions() => new()
    {
        Dock=DockStyle.Fill,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
        WrapContents=true,Margin=Padding.Empty,Padding=new Padding(4,3,4,3)
    };
    internal static void Log(TextBoxBase field)
    {
        field.Font=MonoFont;field.BackColor=Panel;field.ForeColor=Ink;
        field.BorderStyle=BorderStyle.FixedSingle;
    }
    internal static void Wrap(Label label,Control host,int horizontalPadding=24)
    {
        void Measure()
        {
            if(host.ClientSize.Width<=0)return;
            int width=Math.Max(Px(host,120),host.ClientSize.Width-Px(host,horizontalPadding));
            if(label.MaximumSize.Width!=width)label.MaximumSize=new Size(width,0);
        }
        host.SizeChanged+=(_,_)=>Measure();
        label.HandleCreated+=(_,_)=>Measure();
        Measure();
    }
    // Clamp the initial window to the available monitor. Layouts that need
    // more space have their own scrolling regions; do not shrink fonts.
    internal static void FitWorkArea(Form form)
    {
        form.Shown+=(_,_)=>{
            var area=Screen.FromControl(form).WorkingArea;
            int w=Math.Min(form.Width,area.Width),h=Math.Min(form.Height,area.Height);
            if(form.MinimumSize.Width>w||form.MinimumSize.Height>h)
                form.MinimumSize=new Size(Math.Min(form.MinimumSize.Width,w),Math.Min(form.MinimumSize.Height,h));
            if(form.Width!=w||form.Height!=h)form.Size=new Size(w,h);
            if(form.WindowState==FormWindowState.Normal)
                form.Location=new Point(Math.Clamp(form.Left,area.Left,Math.Max(area.Left,area.Right-form.Width)),
                    Math.Clamp(form.Top,area.Top,Math.Max(area.Top,area.Bottom-form.Height)));
        };
    }
}
