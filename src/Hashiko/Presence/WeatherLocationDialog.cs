using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace Hashiko.Presence;

public sealed class WeatherLocationDialog : Form
{
    readonly WeatherLocationController controller;
    readonly bool hasPackCity;
    readonly Label status;
    readonly TextBox details;
    readonly Button windows,ip;
    public WeatherLocationDialog(WeatherLocationController controller,bool hasPackCity=true)
    {
        this.controller=controller;this.hasPackCity=hasPackCity;
        Text=Loc.T("location.title");ClientSize=new Size(680,435);AutoScaleMode=AutoScaleMode.Dpi;
        FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=false;MinimizeBox=false;
        StartPosition=FormStartPosition.CenterScreen;ShowInTaskbar=false;
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(18),ColumnCount=1,RowCount=6};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        foreach(var height in new[]{95f,34f,130f,44f,34f,45f})grid.RowStyles.Add(new RowStyle(SizeType.Absolute,height));
        grid.Controls.Add(new Label{Dock=DockStyle.Fill,Text=Loc.T("location.purpose"),AutoSize=false},0,0);
        status=new Label{Name="location-status",Dock=DockStyle.Fill,AutoSize=false};grid.Controls.Add(status,0,1);
        details=new TextBox{Name="location-details",Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical};
        grid.Controls.Add(details,0,2);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false};
        windows=new Button{Name="windows-location",Text=Loc.T("location.windows"),AutoSize=true};
        ip=new Button{Name="ip-location",Text=Loc.T("location.ip"),AutoSize=true};
        var pack=new Button{Name="pack-default",Text=Loc.T(hasPackCity?"location.default":"location.default_unconfigured"),AutoSize=true};
        windows.Click+=async(_,_)=>await controller.RefreshAsync("windows",requestPermission:true);
        ip.Click+=async(_,_)=>await controller.RefreshAsync("ip",requestPermission:true);
        pack.Click+=(_,_)=>controller.UsePackDefault();
        actions.Controls.AddRange(new Control[]{windows,ip,pack});grid.Controls.Add(actions,0,3);
        var settings=new LinkLabel{Name="privacy-settings",Text=Loc.T("location.settings"),AutoSize=true,Dock=DockStyle.Fill};
        settings.LinkClicked+=(_,_)=>{
            try{Process.Start(new ProcessStartInfo("ms-settings:privacy-location"){UseShellExecute=true});}
            catch{status.Text=Loc.T("location.settings_unavailable");}
        };
        grid.Controls.Add(settings,0,4);
        var close=new Button{Name="close",Text=Loc.T("location.close"),AutoSize=true,DialogResult=DialogResult.Cancel,Anchor=AnchorStyles.Right};
        grid.Controls.Add(close,0,5);CancelButton=close;Controls.Add(grid);
        controller.Changed+=RefreshState;
        FormClosed+=(_,_)=>{controller.Changed-=RefreshState;controller.CancelInteractive();};
        RefreshState();
    }
    void RefreshState()
    {
        if(IsDisposed)return;
        windows.Enabled=ip.Enabled=!controller.Busy;
        status.Text=Loc.T("location.status."+ (controller.Source=="pack"?(hasPackCity?"default":"default_unconfigured"):controller.Status));
        var f=controller.Fix;
        details.Text=f==null?Loc.T("location.no_fix"):string.Join(Environment.NewLine,new[]{
            Loc.T("location.coordinates",f.Latitude.ToString("F5",CultureInfo.InvariantCulture),f.Longitude.ToString("F5",CultureInfo.InvariantCulture)),
            f.AccuracyMeters is{}a?Loc.T("location.accuracy",Math.Ceiling(a).ToString(CultureInfo.InvariantCulture)):Loc.T("location.ip_approximate"),
            f.PublicIp!=null?Loc.T("location.public_ip",f.PublicIp):Loc.T("location.windows_source"),
            Loc.T("location.timestamp",f.Timestamp.ToLocalTime().ToString("g"))
        });
    }
    sealed class OwnerWindow(IntPtr handle) : IWin32Window { public IntPtr Handle=>handle; }
    public static void ShowFor(WeatherLocationController controller,IntPtr owner,bool hasPackCity=true)
    {
        using var form=new WeatherLocationDialog(controller,hasPackCity);
        if(owner!=IntPtr.Zero)form.ShowDialog(new OwnerWindow(owner));else form.ShowDialog();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)controller.Changed-=RefreshState;
        base.Dispose(disposing);
    }
}
