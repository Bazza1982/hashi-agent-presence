using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Hashiko;
using Hashiko.Packs;
using Hashiko.Pipeline;
using Hashiko.Presence;
using Forms=System.Windows.Forms;
using Drawing=System.Drawing;

static partial class Program
{
    static bool genericDragOnly;
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
    static async Task GenericDragNative(string work)
    {
        var output=Path.Combine(work,"native");Directory.CreateDirectory(output);
        bool success=false;string? failure=null;
        try
        {
            Loc.Initialize("zh");
            var loader=new PackLoader(PackLoader.FindPacksRoot(),null);
            var context=AgentContext.Resolve(loader,"apty");
            var desktopStart=DesktopGripPosition();
            var settings=new AppSettings{PictureInPictureEnabled=true,PictureInPicturePositioned=true,
                PictureInPictureX=desktopStart.X,PictureInPictureY=desktopStart.Y};
            using var host=new PipHost(settings,output);
            host.Activate(context,Phase.Simple);await host.Start();
            await Wait(()=>Task.FromResult(host.Engine.GenericPictureInPicture?.Active==true),"drag window ready",40);
            var popup=host.Engine.GenericPictureInPicture!;
            var origin=popup.PhysicalBounds;
            foreach(var screen in Forms.Screen.AllScreens.Where(s=>s.WorkingArea.X<0 ||
                Hashiko.Native.GetMonitorScaleAt(s.Bounds.X+s.Bounds.Width/2,s.Bounds.Y+s.Bounds.Height/2)>1.25))
            {
                var before=popup.PhysicalBounds;var workArea=screen.WorkingArea;
                int targetX=workArea.X+40,targetY=workArea.Y+40;
                await DragGeneric(host,targetX-before.X,targetY-before.Y);
                var actual=Hashiko.Native.GetWindowRect(popup.Hwnd);var rect=popup.PhysicalBounds;
                var scale=Hashiko.Native.GetMonitorScaleAt(workArea.X+workArea.Width/2,workArea.Y+workArea.Height/2);
                observations.Add(new{type="drag-placement",targetX,targetY,rect,native=new{actual.Left,actual.Top,actual.Right,actual.Bottom},scale});
                Check(rect.X==targetX&&rect.Y==targetY&&actual.Left==rect.X&&actual.Top==rect.Y,
                    "Physical drag crosses to "+screen.DeviceName+" without a coordinate jump: "+rect+" native "+actual.Left+","+actual.Top+" target "+targetX+","+targetY);
                Check(rect.Width==(int)Math.Round(GenericPictureInPictureWindow.DesignWidth*scale)&&
                    rect.Height==(int)Math.Round(GenericPictureInPictureWindow.DesignHeight*scale)&&
                    actual.Right-actual.Left==rect.Width&&actual.Bottom-actual.Top==rect.Height,
                    "Native HWND and saved bounds use target DPI "+scale);
                var grip=(System.Windows.Controls.Border)typeof(GenericPictureInPictureWindow)
                    .GetField("_grip",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(popup)!;
                var gripTop=grip.PointToScreen(new System.Windows.Point(0,0));
                var gripBottom=grip.PointToScreen(new System.Windows.Point(0,grip.ActualHeight));
                Check(Math.Abs(gripBottom.Y-gripTop.Y-GenericPictureInPictureWindow.GripHeight*scale)<1.5,
                    "Desktop grip visuals and input keep the target physical DPI "+scale);
                Check(settings.PictureInPicturePositioned&&settings.PictureInPictureX==targetX&&settings.PictureInPictureY==targetY,
                    "Cross-monitor position persists including negative coordinates");
                observations.Add(new{type="cross-monitor-drag",screen=screen.DeviceName,scale,rect});
                settings.PictureInPictureX=origin.X;settings.PictureInPictureY=origin.Y;
                popup.RefreshPlacement();
                await Task.Delay(250);
            }
            var bounds=popup.PhysicalBounds;
            long packed=((long)(ushort)(bounds.Top+bounds.Height/2)<<16)|(ushort)(bounds.Left+bounds.Width/2);
            Check(SendMessage(popup.Hwnd,Hashiko.Native.WM_NCHITTEST,IntPtr.Zero,new IntPtr(packed))==Hashiko.Native.HTTRANSPARENT,
                "The content body returns native transparent hit-testing");
            typeof(GenericPictureInPictureWindow).GetMethod("Unavailable",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!
                .Invoke(popup,null);
            Check(!popup.Active&&!popup.IsVisible&&!host.Engine.SystemResourcesSampling,
                "Simulated renderer failure hides stale content and stops work");
            host.Click("pip-toggle");await Task.Delay(100);
            Check(host.Engine.GenericPictureInPicture==null,"Disabling a failed renderer releases it");
            host.Click("pip-toggle");
            await Wait(()=>Task.FromResult(host.Engine.GenericPictureInPicture?.Active==true),"retry generic renderer",40);
            Check(!ReferenceEquals(popup,host.Engine.GenericPictureInPicture),"Re-enabling recovers with one fresh renderer");
            popup=host.Engine.GenericPictureInPicture!;
            host.Click("pip-toggle");await Task.Delay(150);
            Check(!popup.Active&&!popup.IsVisible,"Cross-monitor generic window hides on disable");
            success=true;
        }
        catch(Exception ex){failure=ex.ToString();throw;}
        finally
        {
            File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{
                passed=success,checks,assertions=passed,observations,traces,failure,actual_mouse_drag=true,isolated_settings=true},
                new JsonSerializerOptions{WriteIndented=true}));
        }
    }
}
