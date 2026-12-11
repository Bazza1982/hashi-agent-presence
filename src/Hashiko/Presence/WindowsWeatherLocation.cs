using Windows.Devices.Geolocation;
using Windows.Security.Authorization.AppCapabilityAccess;

namespace Hashiko.Presence;

/// <summary>Windows owns consent and enforces location access. No Wi-Fi scans or IP inference.</summary>
public sealed class WindowsWeatherLocation : IWindowsWeatherLocation
{
    Geolocator? locator;
    AppCapability? capability;
    public event Action? AccessChanged;
    public LocationPermission CheckAccess()
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19041))return LocationPermission.Unavailable;
        try
        {
            EnsureCapability();
            return capability!.CheckAccess() switch
            {
                AppCapabilityAccessStatus.Allowed=>LocationPermission.Allowed,
                AppCapabilityAccessStatus.DeniedBySystem or AppCapabilityAccessStatus.DeniedByUser=>LocationPermission.Denied,
                _=>LocationPermission.Required
            };
        }
        catch{return LocationPermission.Unavailable;}
    }
    void EnsureCapability()
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19041)||capability!=null)return;
        capability=AppCapability.Create("location");
        capability.AccessChanged+=CapabilityChanged;
    }
    void CapabilityChanged(AppCapability sender,AppCapabilityAccessChangedEventArgs args)=>AccessChanged?.Invoke();
    void StatusChanged(Geolocator sender,StatusChangedEventArgs args)
    {
        if(args.Status==PositionStatus.Disabled)AccessChanged?.Invoke();
    }
    public async Task<LocationPermission> RequestAccessAsync(CancellationToken token)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19041))return LocationPermission.Unavailable;
        // Called directly from the user's button on a foreground native dialog.
        EnsureCapability();
        var access=await Geolocator.RequestAccessAsync().AsTask(token);
        if(access!=GeolocationAccessStatus.Allowed)
            return access==GeolocationAccessStatus.Denied?LocationPermission.Denied:LocationPermission.Required;
        EnsureLocator();
        return LocationPermission.Allowed;
    }
    void EnsureLocator()
    {
        if(locator!=null)return;
        locator=new Geolocator{DesiredAccuracy=PositionAccuracy.High,DesiredAccuracyInMeters=50};
        locator.StatusChanged+=StatusChanged;
    }
    public async Task<WeatherLocationFix> GetPositionAsync(CancellationToken token)
    {
        EnsureLocator();
        var result=await locator!.GetGeopositionAsync(TimeSpan.FromMinutes(2),TimeSpan.FromSeconds(20)).AsTask(token);
        var c=result.Coordinate;
        return new(c.Point.Position.Latitude,c.Point.Position.Longitude,c.Accuracy,c.Timestamp,
            WeatherLocationController.LocalTimeZone(),IsIpBased:c.PositionSource==PositionSource.IPAddress);
    }
    public void Dispose()
    {
        if(locator!=null)locator.StatusChanged-=StatusChanged;
        if(OperatingSystem.IsWindowsVersionAtLeast(10,0,19041)&&capability!=null)
            capability.AccessChanged-=CapabilityChanged;
        locator=null;capability=null;
    }
}
