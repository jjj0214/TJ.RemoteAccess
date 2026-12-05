// SPDX-License-Identifier: GPL-2.0-or-later
using System.Drawing;
using System.Windows.Forms;
using System.Runtime.ExceptionServices;
using TJ.RemoteAccess.UI;
using Xunit;

public sealed class DesktopUiLayoutTests
{
    private static void Sta(Action action)
    {
        Exception? failure=null;
        var worker=new Thread(()=>{try{action();}catch(Exception ex){failure=ex;}});
        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground=true;
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(15)),"WinForms layout test did not complete");
        if(failure is not null)ExceptionDispatchInfo.Capture(failure).Throw();
    }
    [Fact]
    public void SharedActionsHaveNativeButtonSemanticsAndReadableMinimum()
    {
        Sta(()=>{
            using var form=new Form();
            DesktopUi.FormStyle(form);
            using var button=new Button {Text="Update & Restart..."};
            DesktopUi.Action(button,true);
            Assert.True(button.AutoSize);
            Assert.True(button.TabStop);
            Assert.True(button.MinimumSize.Height>=32);
            Assert.Equal("Update  Restart...",button.AccessibleName);
            Assert.True(button.GetPreferredSize(Size.Empty).Height>=32);
            Assert.True(button.GetPreferredSize(Size.Empty).Width>100);
            if(SystemInformation.HighContrast)Assert.True(button.UseVisualStyleBackColor);
            else Assert.Equal(Color.White,button.ForeColor);
            Assert.Equal(AutoScaleMode.Dpi,form.AutoScaleMode);
        });
    }

    [Fact]
    public void ActionsCanWrapAtNarrowWidthWithoutDroppingControls()
    {
        Sta(()=>{
            using var row=DesktopUi.Actions();
            string[] names=["Connect (ID or IP)...","Saved TLS profiles...","Connection options...",
                "Transfer Files...","Connection details","Disconnect"];
            foreach(var name in names)
            {
                var b=new Button{Text=name};
                DesktopUi.Action(b);row.Controls.Add(b);
            }
            Assert.True(row.WrapContents);
            row.MaximumSize=new Size(1200,0);
            Size wide=row.GetPreferredSize(new Size(1200,0));
            row.MaximumSize=new Size(340,0);
            Size narrow=row.GetPreferredSize(new Size(340,0));
            Assert.True(narrow.Height>wide.Height,$"wide={wide}, narrow={narrow}");
            Assert.Equal(names,row.Controls.Cast<Button>().Select(b=>b.Text).ToArray());
        });
    }

    [Fact]
    public void WrappedNoteReflowsWhenHostIsResized()
    {
        Sta(()=>{
            using var host=new Panel{Size=new Size(760,400)};
            var text=new Label{AutoSize=true,Text=string.Join(" ",Enumerable.Repeat("Direct connections require the verified Server identity and authentication.",8))};
            host.Controls.Add(text);
            DesktopUi.Wrap(text,host,24);
            int large=text.GetPreferredSize(Size.Empty).Height;
            host.Width=340;
            int small=text.GetPreferredSize(Size.Empty).Height;
            Assert.True(small>large,$"large={large}, small={small}");
            Assert.InRange(text.MaximumSize.Width,1,host.ClientSize.Width);
            Assert.Equal(0,text.MaximumSize.Height);
        });
    }
}
