using System.IO;

namespace Hashiko.Presence;

public enum LocationPermission { Allowed, Denied, Required, Unavailable }

/// <summary>Kept in memory only. Never serialize a fix into settings, logs or push events.</summary>
public sealed record WeatherLocationFix(double Latitude, double Longitude, double? AccuracyMeters,
    DateTimeOffset Timestamp, string TimeZone, string? City = null, string? PublicIp = null, bool IsIpBased = false)
{
    public void Validate(DateTimeOffset now)
    {
        if (!double.IsFinite(Latitude) || Latitude is < -90 or > 90 ||
            !double.IsFinite(Longitude) || Longitude is < -180 or > 180 ||
            AccuracyMeters is { } a && (!double.IsFinite(a) || a <= 0) ||
            now - Timestamp > TimeSpan.FromMinutes(10) || Timestamp - now > TimeSpan.FromMinutes(2))
            throw new InvalidDataException("Invalid location fix");
        TimeZoneInfo.FindSystemTimeZoneById(TimeZone);
    }
}

/// <summary>The compositor gets coordinates but never the user's IP address.</summary>
public sealed record WeatherLocationView(string Source, string Status, WeatherLocationFix? Fix, string TimeZone);

public interface IWindowsWeatherLocation : IDisposable
{
    LocationPermission CheckAccess();
    Task<LocationPermission> RequestAccessAsync(CancellationToken token);
    Task<WeatherLocationFix> GetPositionAsync(CancellationToken token);
    event Action? AccessChanged;
}
public interface IIpWeatherLocation
{
    Task<WeatherLocationFix> GetPositionAsync(CancellationToken token);
}

public sealed class WeatherLocationController : IDisposable
{
    readonly AppSettings settings;
    readonly IWindowsWeatherLocation windows;
    readonly IIpWeatherLocation ip;
    readonly Action<WeatherLocationView?> apply;
    readonly Action save;
    readonly Action<Action> dispatch;
    readonly Func<DateTimeOffset> now;
    CancellationTokenSource? pending;
    long revision;
    bool interactive,disposed;
    DateTimeOffset nextRefresh;
    public WeatherLocationFix? Fix { get; private set; }
    public string Status { get; private set; } = "required";
    public string Source => settings.WeatherLocationSource;
    public bool Busy => pending != null;
    public event Action? Changed;

    public static string NormalizeSource(string? source) => source is "windows" or "ip" ? source : "pack";
    public static string LocalTimeZone()
    {
        var id=TimeZoneInfo.Local.Id;
        return TimeZoneInfo.TryConvertWindowsIdToIanaId(id,out var iana)?iana:id;
    }
    public WeatherLocationController(AppSettings settings,IWindowsWeatherLocation windows,IIpWeatherLocation ip,
        Action<WeatherLocationView?> apply,Action save,Action<Action>? dispatch=null,Func<DateTimeOffset>? now=null)
    {
        this.settings=settings;this.windows=windows;this.ip=ip;this.apply=apply;this.save=save;
        this.dispatch=dispatch??(f=>f());this.now=now??(()=>DateTimeOffset.UtcNow);
        settings.WeatherLocationSource=NormalizeSource(settings.WeatherLocationSource);
        windows.AccessChanged+=OnAccessChanged;
        Publish();
    }
    void Publish()
    {
        apply(Source=="pack"?null:new(Source,Status,Fix,Fix?.TimeZone??LocalTimeZone()));
        Changed?.Invoke();
    }
    void Cancel()
    {
        revision++;
        var p=pending;pending=null;
        if(p!=null){p.Cancel();p.Dispose();}
    }
    public void UsePackDefault()
    {
        Cancel();Fix=null;Status="required";settings.WeatherLocationSource="pack";nextRefresh=default;
        Publish();save();
    }
    void OnAccessChanged()=>dispatch(()=>{
        if(disposed)return;
        if(windows.CheckAccess()==LocationPermission.Allowed)return;
        Cancel();Fix=null;Status="denied";nextRefresh=now().AddMinutes(1);Publish();
    });

    /// <summary>Only the foreground settings dialog requests Windows consent.</summary>
    public async Task RefreshAsync(string source,bool requestPermission)
    {
        if(disposed||source is not ("windows" or "ip"))return;
        Cancel();Fix=null;interactive=requestPermission;
        var changed=Source!=source;settings.WeatherLocationSource=source;if(changed)save();
        Status="locating";
        var cts=new CancellationTokenSource(TimeSpan.FromSeconds(45));pending=cts;var epoch=revision;
        Changed?.Invoke();
        try
        {
            var permission=requestPermission
                ?await windows.RequestAccessAsync(cts.Token):windows.CheckAccess();
            if(epoch!=revision||disposed)return;
            if(permission!=LocationPermission.Allowed)
            {
                Status=permission==LocationPermission.Denied?"denied":permission==LocationPermission.Required?"required":"unavailable";
                return;
            }
            var fix=source=="windows"?await windows.GetPositionAsync(cts.Token):await ip.GetPositionAsync(cts.Token);
            fix.Validate(now());
            if(epoch!=revision||disposed)return;
            Fix=fix;Status="ready";
        }
        catch(OperationCanceledException){if(epoch==revision)Status="unavailable";}
        catch(UnauthorizedAccessException){if(epoch==revision)Status="denied";}
        catch { if(epoch==revision)Status="unavailable"; } // Never log coordinate-bearing URLs or responses.
        finally
        {
            if(epoch==revision&&!disposed)
            {
                pending=null;cts.Dispose();nextRefresh=now().AddMinutes(Status=="ready"?15:1);
                Publish();
            }
        }
    }
    /// <summary>Called while the calibrated widget is actually on screen; never prompts.</summary>
    public void Tick(bool visible)
    {
        if(disposed||Source=="pack")return;
        if(!visible)
        {
            if(Busy&&!interactive){Cancel();Status=Fix!=null?"ready":"required";nextRefresh=now().AddMinutes(1);}
            return;
        }
        if(Busy||now()<nextRefresh)return;
        _=RefreshAsync(Source,requestPermission:false);
    }
    public void CancelInteractive()
    {
        if(!Busy||!interactive)return;
        Cancel();Status="unavailable";nextRefresh=now().AddMinutes(15);Publish();
    }
    public void Dispose(){if(disposed)return;disposed=true;windows.AccessChanged-=OnAccessChanged;Cancel();windows.Dispose();Fix=null;}
}
