using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Hashiko.Presence;

/// <summary>Optional, explicitly selected IP approximation. Caller must first pass Windows consent.</summary>
public sealed class IpWeatherLocation : IIpWeatherLocation
{
    readonly HttpClient http;
    static readonly HttpClient Shared=new(){Timeout=TimeSpan.FromSeconds(12)};
    public IpWeatherLocation(HttpClient? http=null)=>this.http=http??Shared;
    public async Task<WeatherLocationFix> GetPositionAsync(CancellationToken token)
    {
        // No IP in the URL; the provider identifies this client's public egress.
        using var response=await http.GetAsync(
            "https://ipwho.is/?fields=success,ip,latitude,longitude,city,timezone.id",HttpCompletionOption.ResponseHeadersRead,token);
        response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentLength>16384)throw new InvalidDataException("Location response too large");
        await using var stream=await response.Content.ReadAsStreamAsync(token);
        using var buffer=new MemoryStream();var bytes=new byte[2048];
        int n;
        while((n=await stream.ReadAsync(bytes,token))>0)
        {
            if(buffer.Length+n>16384)throw new InvalidDataException("Location response too large");
            buffer.Write(bytes,0,n);
        }
        return Parse(buffer.ToArray(),DateTimeOffset.UtcNow);
    }
    public static WeatherLocationFix Parse(ReadOnlyMemory<byte> data,DateTimeOffset now)
    {
        using var json=JsonDocument.Parse(data);var r=json.RootElement;
        if(!r.TryGetProperty("success",out var success)||success.ValueKind!=JsonValueKind.True)
            throw new InvalidDataException("IP location unavailable");
        var address=r.GetProperty("ip").GetString();
        if(!IPAddress.TryParse(address,out var ip)||IPAddress.IsLoopback(ip)||ip.Equals(IPAddress.Any)||ip.Equals(IPAddress.IPv6Any))
            throw new InvalidDataException("Invalid public IP");
        var city=r.TryGetProperty("city",out var name)?name.GetString():null;
        if(city?.Length>80)throw new InvalidDataException("Invalid city");
        var fix=new WeatherLocationFix(r.GetProperty("latitude").GetDouble(),r.GetProperty("longitude").GetDouble(),
            null,now,r.GetProperty("timezone").GetProperty("id").GetString()!,city,address,IsIpBased:true);
        fix.Validate(now);return fix;
    }
}
