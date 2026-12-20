using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TopBar.Services;

internal sealed class WeatherDay
{
    public string Date { get; set; } = string.Empty;
    public int Code { get; set; }
    public bool NightOnly { get; set; }
    public string? Description { get; set; }
    public double Max { get; set; }
    public double Min { get; set; }
}

/// <summary>What the card shows, and what is kept on disk between runs.</summary>
internal sealed class WeatherSnapshot
{
    public string Source { get; set; } = "Open-Meteo";
    public string Province { get; set; } = "";
    public string? Station { get; set; }
    public string? Condition { get; set; }
    public bool ForecastCondition { get; set; }
    public DateTime? ObservedUtc { get; set; }
    public string City { get; set; } = string.Empty;
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public DateTime LocatedAt { get; set; }

    public DateTime FetchedAt { get; set; }
    public string ObservedAt { get; set; } = string.Empty;
    public double Temperature { get; set; }
    public double? Apparent { get; set; }
    public int? Humidity { get; set; }
    public double? Wind { get; set; }
    public int Code { get; set; }
    public bool IsDay { get; set; }
    public List<WeatherDay> Days { get; set; } = new();

    /// <summary>The last attempt failed, so what is shown is the previous reading.</summary>
    [JsonIgnore]
    public bool Offline { get; set; }
}

/// <summary>
/// Where the weather comes from. The location is read from the public IP address, the forecast from
/// Open-Meteo; neither needs a key. Both are asked for rarely: the forecast every fifteen minutes,
/// the location every six hours, and the answer is kept on disk so a restart shows it at once.
/// </summary>
internal sealed class WeatherService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan RelocateEvery = TimeSpan.FromHours(6);
    private static readonly JsonSerializerOptions FileOptions = new() { WriteIndented = true };

    private static string CachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiquidGlass", "weather.json");

    private readonly object _gate = new();
    private bool _busy;
    private DateTime _lastComplaint = DateTime.MinValue;
    private DateTime _nextAttempt = DateTime.MinValue;

    // The city the user chose, empty for "wherever this machine is". Once chosen it is looked up
    // once and then stays put, so it does not drift with the IP address.
    private string _city;
    private (string Name, double Latitude, double Longitude,string Province)? _fixed;

    // A request that came in while one was running, and a reading on disk that belongs to another
    // city than the one chosen: both mean the next look has to happen whatever the clock says.
    private int _revision;
    private bool _again;
    private bool _mustRefresh;

    /// <summary>Set while the program runs with --debug, so every request can be counted.</summary>
    public static Action<string>? Debug { get; set; }

    public WeatherSnapshot? Snapshot { get; private set; }

    /// <summary>True once a request has been made, so the card can tell waiting from nothing found.</summary>
    public bool Tried { get; private set; }

    public event Action? Updated;

    public WeatherService(string city)
    {
        _city = city?.Trim() ?? string.Empty;
        Snapshot = Load();
        // What is on disk may be the weather of somewhere else, so a chosen city is looked up again
        // at least once. The card shows the old reading until the new one arrives.
        if (_city.Length>0 && Snapshot is { } last && last.City.TrimEnd('市')!=_city.TrimEnd('市'))
            Snapshot=null;
        _mustRefresh = _city.Length > 0;
        if (Snapshot is { } cached && _city.Length>0 && cached.City==_city)
        {
            _fixed=(cached.City,cached.Latitude,cached.Longitude,cached.Province);
            _mustRefresh=false;
            if(cached.Province=="" && cached.City.Any(ch=>ch>='一' && ch<='龥'))
            {
                _fixed=null;
                _mustRefresh=true;
            }
        }
    }

    /// <summary>
    /// Takes the city the user typed. The name it is known by comes back, or nothing when no such
    /// place is found and nothing is changed. An empty name goes back to the IP location.
    /// </summary>
    public async Task<string?> ChooseCityAsync(string city)
    {
        city = city.Trim();
        if (city.Length == 0)
        {
            _revision++;
            Snapshot=null;
            _city = string.Empty;
            _fixed = null;
            _mustRefresh = true;
            _nextAttempt = DateTime.MinValue;
            return string.Empty;
        }

        var found = await GeocodeAsync(city);
        if (found is null) return null;

        _revision++;
        if(_city!=city) Snapshot=null;
        _city = city;
        _fixed = found;
        _mustRefresh = true;
        _nextAttempt = DateTime.MinValue;
        return found.Value.Name;
    }

    /// <summary>
    /// A reading is due every fifteen minutes. A request that failed leaves the reading as old as it
    /// was, so without the second test the card would ask again every second for as long as the
    /// network is down.
    /// </summary>
    public bool IsDue =>
        DateTime.UtcNow >= _nextAttempt &&
        (_mustRefresh || Snapshot is null || DateTime.UtcNow - Snapshot.FetchedAt >= RefreshEvery);

    public async Task RefreshAsync(bool force = false)
    {
        lock (_gate)
        {
            // A request that arrives while one is running is not thrown away: a city just chosen has
            // to take effect even when the reading before it is still on its way.
            if (_busy)
            {
                if (force) _again = true;
                return;
            }
            _busy = true;
        }

        while (true)
        {
            int revision=_revision;
            try
            {
                if (force || IsDue)
                {
                    Debug?.Invoke("weather: asking");
                    await RefreshCoreAsync(revision);
                    if(revision==_revision) _nextAttempt=DateTime.MinValue;
                }
            }
            catch(Exception ex)
            {
                if (revision==_revision)
                {
                    if (DateTime.UtcNow - _lastComplaint > TimeSpan.FromMinutes(30))
                    {
                        _lastComplaint = DateTime.UtcNow;
                        App.Log(ex);
                    }
                    _nextAttempt = DateTime.UtcNow.AddMinutes(2);
                    MarkOffline();
                }
            }
            // Consume requests queued during the await before releasing the busy flag.
            lock (_gate)
            {
                if (!_again) { _busy=false; return; }
                _again=false;
                force=true;
            }
        }
    }

    private async Task RefreshCoreAsync(int revision)
    {
        Tried = true;
        WeatherSnapshot? previous = Snapshot;

        string city;
        double latitude, longitude;
        DateTime locatedAt;

        if (_city.Length > 0)
        {
            if (_fixed is null)
            {
                var found = await GeocodeAsync(_city)
                          ?? throw new InvalidOperationException($"找不到城市 {_city}");
                if(revision!=_revision)return;
                _fixed=found;
            }
            city = _fixed.Value.Name;
            latitude = _fixed.Value.Latitude;
            longitude = _fixed.Value.Longitude;
            locatedAt = DateTime.UtcNow;
        }
        else
        {
            bool stale = previous is null || DateTime.UtcNow - previous.LocatedAt >= RelocateEvery;
            if (stale)
            {
                (city, latitude, longitude) = await LocateAsync();
            }
            else
            {
                city = previous!.City;
                latitude = previous.Latitude;
                longitude = previous.Longitude;
            }
            locatedAt = stale ? DateTime.UtcNow : previous!.LocatedAt;
        }

        if(revision!=_revision)return;
        var province=_fixed?.Province??"";
        if(province.Length>0)
        {
            try
            {
                var station=previous?.City==city && previous.Province==province?previous.Station:null;
                var reading=await NmcWeather.ReadAsync(Http,city,province,station);
                if(revision!=_revision)return;
                if(reading!=null)
                {
                    reading.Latitude=latitude;
                    reading.Longitude=longitude;
                    reading.LocatedAt=locatedAt;
                    Snapshot=reading;
                    _mustRefresh=false;
                    Save(reading);
                    Updated?.Invoke();
                    return;
                }
            }
            catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException or InvalidOperationException or FormatException or KeyNotFoundException)
            {
                Debug?.Invoke("中央气象台不可用，尝试备用源 "+ex.Message);
            }
            if(revision!=_revision)return;
        }
        string url =
            "https://api.open-meteo.com/v1/forecast" +
            $"?latitude={latitude.ToString("0.####", CultureInfo.InvariantCulture)}" +
            $"&longitude={longitude.ToString("0.####", CultureInfo.InvariantCulture)}" +
            "&current=temperature_2m,relative_humidity_2m,apparent_temperature,is_day,weather_code,wind_speed_10m" +
            "&daily=weather_code,temperature_2m_max,temperature_2m_min" +
            "&timezone=auto&forecast_days=3";

        using JsonDocument document = JsonDocument.Parse(await Http.GetStringAsync(url));
        JsonElement root = document.RootElement;
        JsonElement current = root.GetProperty("current");
        JsonElement daily = root.GetProperty("daily");

        var snapshot = new WeatherSnapshot
        {
            City = city,
            Province=province,
            Latitude = latitude,
            Longitude = longitude,
            LocatedAt = locatedAt,
            FetchedAt = DateTime.UtcNow,
            ObservedAt = TimeOf(current.GetProperty("time").GetString()),
            Temperature = current.GetProperty("temperature_2m").GetDouble(),
            Apparent = current.GetProperty("apparent_temperature").GetDouble(),
            Humidity = (int)Math.Round(current.GetProperty("relative_humidity_2m").GetDouble()),
            Wind = current.GetProperty("wind_speed_10m").GetDouble(),
            Code = current.GetProperty("weather_code").GetInt32(),
            IsDay = current.GetProperty("is_day").GetInt32() != 0,
        };

        var dates = daily.GetProperty("time");
        var codes = daily.GetProperty("weather_code");
        var highs = daily.GetProperty("temperature_2m_max");
        var lows = daily.GetProperty("temperature_2m_min");
        for (int i = 0; i < dates.GetArrayLength(); i++)
        {
            snapshot.Days.Add(new WeatherDay
            {
                Date = dates[i].GetString() ?? string.Empty,
                Code = codes[i].GetInt32(),
                Max = highs[i].GetDouble(),
                Min = lows[i].GetDouble(),
            });
        }

        if(revision!=_revision)return;
        Snapshot = snapshot;
        _mustRefresh = false;
        Save(snapshot);
        Updated?.Invoke();
    }

    /// <summary>
    /// The city from the public IP address. The first service answers over an encrypted connection
    /// but names the city in English, so the forecast service is asked to say the same name in
    /// Chinese. Where it cannot, the second service is asked: it answers in Chinese, but only over
    /// a plain connection. The English name is the last resort.
    /// </summary>
    private static async Task<(string City, double Latitude, double Longitude)> LocateAsync()
    {
        string? english = null;
        double latitude = 0, longitude = 0;

        try
        {
            using JsonDocument document = JsonDocument.Parse(await Http.GetStringAsync("https://ipwho.is/"));
            JsonElement root = document.RootElement;
            if (!root.TryGetProperty("success", out JsonElement ok) || ok.ValueKind != JsonValueKind.True)
                throw new InvalidOperationException("定位服务没有返回位置");

            english = root.GetProperty("city").GetString() ?? string.Empty;
            latitude = root.GetProperty("latitude").GetDouble();
            longitude = root.GetProperty("longitude").GetDouble();

            string? local = await LocalizeAsync(english, latitude, longitude);
            if (local is not null)
            {
                Debug?.Invoke($"weather: located by ipwho.is as {local} ({latitude:0.00},{longitude:0.00})");
                return (local, latitude, longitude);
            }
            Debug?.Invoke($"weather: no Chinese name for {english}, asking the other service");
        }
        catch (Exception ex)
        {
            Debug?.Invoke("weather: ipwho.is failed: " + ex.Message);
        }

        try
        {
            using JsonDocument fallback = JsonDocument.Parse(await Http.GetStringAsync(
                "http://ip-api.com/json/?lang=zh-CN&fields=status,city,lat,lon"));
            JsonElement second = fallback.RootElement;
            if (second.GetProperty("status").GetString() == "success")
            {
                Debug?.Invoke("weather: located by ip-api.com");
                return (second.GetProperty("city").GetString() ?? string.Empty,
                        second.GetProperty("lat").GetDouble(),
                        second.GetProperty("lon").GetDouble());
            }
        }
        catch (Exception ex)
        {
            Debug?.Invoke("weather: ip-api.com failed: " + ex.Message);
        }

        if (english is not null)
        {
            Debug?.Invoke($"weather: falling back to the name as it came: {english}");
            return (english, latitude, longitude);
        }

        throw new InvalidOperationException("无法确定当前城市");
    }

    /// <summary>The place the forecast service knows by this name, with its coordinates.</summary>
    private static async Task<(string Name, double Latitude, double Longitude,string Province)?> GeocodeAsync(string city)
    {
        try
        {
            // The bare city name resolves to the former county in the fallback geocoder.
            if(city is "芜湖" or "芜湖市") return ("芜湖",31.35,118.43,"安徽");
            string url = "https://geocoding-api.open-meteo.com/v1/search?name=" + Uri.EscapeDataString(city) +
                         "&count=1&language=zh&format=json";
            using JsonDocument document = JsonDocument.Parse(await Http.GetStringAsync(url));
            if (!document.RootElement.TryGetProperty("results", out JsonElement results) || results.GetArrayLength() == 0)
                return null;

            JsonElement first = results[0];
            string? name = first.GetProperty("name").GetString();
            if (string.IsNullOrEmpty(name)) return null;
            string province=first.TryGetProperty("country_code",out var cc) && cc.GetString()=="CN" && first.TryGetProperty("admin1",out var admin) ? admin.GetString()??"" : "";
            return (name, first.GetProperty("latitude").GetDouble(), first.GetProperty("longitude").GetDouble(),province.TrimEnd('省','市'));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// The name of the city in Chinese, from the place the forecast service knows, or nothing when it
    /// does not know a place by that name near these coordinates: a place of the same name in
    /// another province is not this city.
    /// </summary>
    private static async Task<string?> LocalizeAsync(string city, double latitude, double longitude)
    {
        if (string.IsNullOrWhiteSpace(city)) return null;

        try
        {
            string url = "https://geocoding-api.open-meteo.com/v1/search?name=" + Uri.EscapeDataString(city) +
                         "&count=5&language=zh&format=json";
            using JsonDocument document = JsonDocument.Parse(await Http.GetStringAsync(url));
            if (!document.RootElement.TryGetProperty("results", out JsonElement results)) return null;

            string? best = null;
            double bestDistance = double.MaxValue;
            foreach (JsonElement place in results.EnumerateArray())
            {
                double dLat = place.GetProperty("latitude").GetDouble() - latitude;
                double dLon = place.GetProperty("longitude").GetDouble() - longitude;
                double distance = Math.Sqrt(dLat * dLat + dLon * dLon);
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                best = place.GetProperty("name").GetString();
            }
            return bestDistance <= 1.5 ? best : null;
        }
        catch
        {
            return null;
        }
    }

    private static string TimeOf(string? iso)
    {
        // The service answers in local time, as 2026-12-06T20:00.
        if (string.IsNullOrEmpty(iso)) return string.Empty;
        int cut = iso.IndexOf('T');
        return cut < 0 ? iso : iso[(cut + 1)..];
    }

    private void MarkOffline()
    {
        Tried = true;
        if (Snapshot is null)
        {
            Updated?.Invoke();
            return;
        }
        Snapshot.Offline = true;
        Updated?.Invoke();
    }

    private static WeatherSnapshot? Load()
    {
        try
        {
            if (!File.Exists(CachePath)) return null;
            return JsonSerializer.Deserialize<WeatherSnapshot>(File.ReadAllText(CachePath));
        }
        catch
        {
            // A cache that cannot be read is simply no cache.
            return null;
        }
    }

    private static void Save(WeatherSnapshot snapshot)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            File.WriteAllText(CachePath, JsonSerializer.Serialize(snapshot, FileOptions));
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }
}
