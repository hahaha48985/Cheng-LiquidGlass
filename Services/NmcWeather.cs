using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Net.Http;

namespace TopBar.Services;

// This provider uses China Standard Time. All timestamps stored in the cache are UTC.
internal static class NmcWeather
{
    private static readonly TimeSpan Zone=TimeSpan.FromHours(8);
    private static readonly Dictionary<string,string> Provinces=new()
    {
        ["北京"]="ABJ",
        ["天津"]="ATJ",
        ["河北"]="AHE",
        ["山西"]="ASX",
        ["内蒙古自治区"]="ANM",
        ["辽宁"]="ALN",
        ["吉林"]="AJL",
        ["黑龙江"]="AHL",
        ["上海"]="ASH",
        ["江苏"]="AJS",
        ["浙江"]="AZJ",
        ["安徽"]="AAH",
        ["福建"]="AFJ",
        ["江西"]="AJX",
        ["山东"]="ASD",
        ["河南"]="AHA",
        ["湖北"]="AHB",
        ["湖南"]="AHN",
        ["广东"]="AGD",
        ["广西壮族自治区"]="AGX",
        ["海南"]="AHI",
        ["重庆"]="ACQ",
        ["四川"]="ASC",
        ["贵州"]="AGZ",
        ["云南"]="AYN",
        ["西藏自治区"]="AXZ",
        ["陕西"]="ASN",
        ["甘肃"]="AGS",
        ["青海"]="AQH",
        ["宁夏回族自治区"]="ANX",
        ["新疆维吾尔自治区"]="AXJ",
        ["香港特别行政区"]="AXG",
        ["澳门特别行政区"]="AAM",
        ["台湾"]="ATW"
    };
    private static string Short(string city)=>city.Trim().TrimEnd('市');
    private static string? Text(JsonElement obj,string key) =>
        obj.TryGetProperty(key,out var v) && v.ToString() is not ("" or "9999" or "-" or "null") ? v.ToString():null;

    private static double? Number(JsonElement obj,string key,double min,double max) =>
        double.TryParse(Text(obj,key),NumberStyles.Float,CultureInfo.InvariantCulture,out double n) && n>=min && n<=max ? n:null;

    private static int Code(string? text) => text switch
    {
        null=>-1, "晴"=>0, "多云"=>2, "阴"=>3,
        _ when text.Contains("雷")=>95,
        _ when text.Contains("大雪") || text.Contains("暴雪")=>75,
        _ when text.Contains("中雪")=>73, _ when text.Contains("雪")=>71,
        _ when text.Contains("雾") || text.Contains("霾")=>45,
        _ when text.Contains("暴雨")=>82, _ when text.Contains("大雨")=>65,
        _ when text.Contains("中雨")=>63, _ when text.Contains("雨")=>61, _=>-1
    };

    internal static async Task<WeatherSnapshot?> ReadAsync(HttpClient client,string city,string province,string? station)
    {
        if(!Provinces.TryGetValue(province,out var region))return null;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        const string api="https://www.nmc.cn/rest/";
        if(string.IsNullOrWhiteSpace(station))
        {
            using var list=JsonDocument.Parse(await client.GetStringAsync(api+"province/"+region,timeout.Token));
            foreach(var entry in list.RootElement.EnumerateArray())
                if(Short(Text(entry,"city")??"")==Short(city)){station=Text(entry,"code");break;}
            if(string.IsNullOrEmpty(station))return null;
        }
        var url=api+"weather?stationid="+Uri.EscapeDataString(station);
        using var doc=JsonDocument.Parse(await client.GetStringAsync(url,timeout.Token));
        return Parse(doc.RootElement.GetProperty("data"),city,province,station,DateTime.UtcNow);
    }

    internal static WeatherSnapshot Parse(JsonElement data,string city,string province,string station,DateTime now)
    {
        var real=data.GetProperty("real");
        var site=real.GetProperty("station");
        if(Short(Text(site,"city")??"")!=Short(city) || Text(site,"code")!=station)
            throw new InvalidDataException("气象站不匹配");
        var weather=real.GetProperty("weather");
        DateTime Local(string key,JsonElement item)=>DateTime.ParseExact(Text(item,key)??"", "yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture);
        var local=Local("publish_time",real);
        var utc=new DateTimeOffset(local,Zone).UtcDateTime;
        if(now-utc>TimeSpan.FromHours(2) || utc>now.AddMinutes(10))throw new InvalidDataException("实况发布时间异常");
        bool isDay=local.Hour is >=6 and <18;
        if(real.TryGetProperty("sunriseSunset",out var sun) && Text(sun,"sunrise")!=null && Text(sun,"sunset")!=null)
            isDay=local>=Local("sunrise",sun) && local<Local("sunset",sun);
        var result=new WeatherSnapshot{
            Source="中央气象台",Station=station,Province=province,City=city,ObservedUtc=utc,
            ObservedAt=local.ToString("HH:mm"),FetchedAt=now,IsDay=isDay,
            Temperature=Number(weather,"temperature",-90,65)??throw new InvalidDataException("缺少气温"),
            Apparent=Number(weather,"feelst",-120,95),Humidity=(int?)Number(weather,"humidity",0,100),
            Wind=Number(real.GetProperty("wind"),"speed",0,150)*3.6,Condition=Text(weather,"info")
        };
        DateTime today=(now+Zone).Date;
        foreach(var d in data.GetProperty("tempchart").EnumerateArray())
        {
            if(!DateTime.TryParseExact(Text(d,"time"),"yyyy/MM/dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))continue;
            string? day=Text(d,"day_text"),night=Text(d,"night_text");
            if(date==local.Date && result.Condition==null)
            {
                result.Condition=isDay?day:night;
                result.ForecastCondition=result.Condition!=null;
            }
            if(date<today || date>=today.AddDays(3))continue;
            var max=Number(d,"max_temp",-90,65);
            var min=Number(d,"min_temp",-90,65);
            if(max==null || min==null || min>max)continue;
            result.Days.Add(new WeatherDay{Date=date.ToString("yyyy-MM-dd"),Max=max.Value,Min=min.Value,Code=Code(day??night),NightOnly=day==null && night!=null,Description=day??night});
        }
        result.Code=Code(result.Condition);
        result.Days.Sort((a,b)=>string.CompareOrdinal(a.Date,b.Date));
        if(result.Days.Count<2)throw new InvalidDataException("预报数据不完整");
        return result;
    }
}
