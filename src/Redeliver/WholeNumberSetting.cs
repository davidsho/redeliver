using System.Globalization;

namespace Redeliver;

/// <summary>Reads a whole number of something, such as days, from an environment variable.</summary>
internal static class WholeNumberSetting
{
    public static int Read(IConfiguration configuration, string setting, string unit, int defaultValue, int most)
    {
        var text = configuration[setting];
        var value = defaultValue;
        if (!string.IsNullOrWhiteSpace(text)
            && (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) || value < 1 || value > most))
        {
            throw new InvalidSettingException(
                $"{setting} must be a whole number of {unit} from 1 to {most}, such as {defaultValue}.");
        }

        return value;
    }
}
