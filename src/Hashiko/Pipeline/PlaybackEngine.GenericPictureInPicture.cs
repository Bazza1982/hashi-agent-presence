using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Hashiko.Presence;

namespace Hashiko.Pipeline;

public sealed partial class PlaybackEngine
{
    private AppSettings? _genericSettings;
    private Action? _saveGeneric;
    private GenericPictureInPictureWindow? _genericWindow;
    private bool _genericStageVisible, _genericWatching;
    public GenericPictureInPictureWindow? GenericPictureInPicture => _genericWindow;
    public bool UsesGenericPictureInPicture => _genericSettings != null && _liveSurface == null;
    public event Action<System.Drawing.Point>? PictureInPictureMenuRequested;

    public void ConfigureGenericPictureInPicture(AppSettings settings, Action save)
    {
        _genericSettings=settings;_saveGeneric=save;
        settings.PictureInPictureStyle=GenericPictureInPictureWindow.NormalizeStyle(settings.PictureInPictureStyle);
    }
    public void RefreshGenericPictureInPictureStyle()=>_genericWindow?.ApplyStyle();
    public void ResetGenericPictureInPicturePosition()=>_genericWindow?.ResetPosition();
    public void RefreshGenericPictureInPicturePlacement()=>_genericWindow?.RefreshPlacement();

    private void ReconcileGenericPictureInPicture()
    {
        bool watch=!_disposed&&_ready&&UsesGenericPictureInPicture&&_liveSurfaceEnabled&&
            _presentationVisible&&!_liveSurfacePaused;
        if(_ready&&_genericWatching!=watch)
        {
            _genericWatching=watch;_genericStageVisible=false;
            Send($"hashiko.observeGenericPictureInPicture({(watch?"true":"false")})");
        }
        bool wanted=watch&&_genericStageVisible;
        if(!wanted)
        {
            if(!watch&&_genericWindow?.Failed==true)
            {
                var failed=_genericWindow;_genericWindow=null;
                failed.ActiveChanged-=ReconcileResourceMonitor;failed.Dispose();
            }
            else _genericWindow?.SetActive(false);
            return;
        }
        if(_genericWindow==null)
        {
            if(_env==null||_genericSettings==null||_saveGeneric==null)return;
            _genericWindow=new(_genericSettings,_saveGeneric,_env,()=>{
                var win=Window.GetWindow(Host);
                return win==null?IntPtr.Zero:new WindowInteropHelper(win).Handle;
            });
            _genericWindow.ActiveChanged+=ReconcileResourceMonitor;
            _genericWindow.MenuRequested+=p=>PictureInPictureMenuRequested?.Invoke(p);
        }
        var locale=new{language=Loc.Code(Loc.Effective),strings=Loc.WithPrefix("widget.")};
        _genericWindow.SetLocale(JsonSerializer.Serialize(locale));
        _genericWindow.SetContent(JsonSerializer.Serialize(_liveSurfaceContent));
        _genericWindow.SetActive(true);
    }
}
