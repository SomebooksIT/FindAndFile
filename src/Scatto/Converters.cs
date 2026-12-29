using System.Globalization;
using System.IO;
using System.Windows.Data;
using Scatto.Core;

namespace Scatto;

sealed class DateTextConverter : IValueConverter
{
    public static readonly DateTextConverter Instance = new();
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is Entry entry ? entry.DateText(DateTime.Now) : "";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

sealed class ParentFolderConverter : IValueConverter
{
    public static readonly ParentFolderConverter Instance = new();
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Path.GetDirectoryName((string)value) ?? "";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
