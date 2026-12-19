using System.Collections.Generic;
using System.Configuration;

namespace BetterJoy.Platform;

public interface IConfigProvider
{
    string? GetValue(string key);
    void SetValue(string key, string value);
    IReadOnlyDictionary<string, string> GetAll();
}

public sealed class AppConfigProvider : IConfigProvider
{
    public static readonly AppConfigProvider Instance = new();

    public string? GetValue(string key) => ConfigurationManager.AppSettings[key];

    public void SetValue(string key, string value)
    {
        var config = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.None);
        if (config.AppSettings.Settings[key] != null)
        {
            config.AppSettings.Settings[key].Value = value;
        }
        else
        {
            config.AppSettings.Settings.Add(key, value);
        }
        config.Save(ConfigurationSaveMode.Modified);
        ConfigurationManager.RefreshSection("appSettings");
    }

    public IReadOnlyDictionary<string, string> GetAll()
    {
        var dict = new Dictionary<string, string>();
        foreach (var key in ConfigurationManager.AppSettings.AllKeys)
        {
            if (key != null && ConfigurationManager.AppSettings[key] is { } val)
            {
                dict[key] = val;
            }
        }
        return dict;
    }
}
