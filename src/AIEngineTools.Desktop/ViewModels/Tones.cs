using Avalonia.Data.Converters;

namespace AIEngineTools.Desktop.ViewModels;

public static class Tones
{
    public static readonly IValueConverter IsAttention = new FuncValueConverter<string, bool>(t => t == "attention");
    public static readonly IValueConverter IsError = new FuncValueConverter<string, bool>(t => t == "error");
    public static readonly IValueConverter IsSuccess = new FuncValueConverter<string, bool>(t => t == "success");
    public static readonly IValueConverter IsP1 = new FuncValueConverter<string, bool>(t => t == "P1");
    public static readonly IValueConverter IsP2 = new FuncValueConverter<string, bool>(t => t == "P2");
    public static readonly IValueConverter IsP4 = new FuncValueConverter<string, bool>(t => t == "P4");
}
