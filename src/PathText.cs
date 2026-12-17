using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace DshLabels
{
    // Keep the filename visible in narrow windows. Clipboard, confirmation and reports always use the full path.
    internal sealed class PathText : IMultiValueConverter
    {
        static readonly Typeface face=new Typeface("Microsoft YaHei UI");
        static double Width(string text)
        {
            return new FormattedText(text,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,face,14,Brushes.Black,null,TextFormattingMode.Display,1.0).WidthIncludingTrailingWhitespace;
        }
        public object Convert(object[] values,Type targetType,object parameter,CultureInfo culture)
        {
            string path=values[0] as string;
            if (String.IsNullOrEmpty(path) || !(values[1] is double)) return path;
            double max=((double)values[1]-10)*0.96;
            if (max<65 || Width(path)<max) return path;
            string prefix=path.Length>=3 && path[1]==':' ? path.Substring(0,3)+"…" : "…";
            int split=path.LastIndexOf('\\');
            if(split>2 && split<path.Length-1) {
                string suffix=path.Substring(split);
                if(Width(prefix+suffix)<max) {
                    int next=path.LastIndexOf('\\',split-1);
                    while(next>2 && Width(prefix+path.Substring(next))<max) {
                        suffix=path.Substring(next);
                        next=path.LastIndexOf('\\',next-1);
                    }
                    return prefix+suffix;
                }
            }
            string left=path.Substring(0,Math.Min(path.Length,6))+"…";
            int lo=0,hi=path.Length-1;
            while (lo<hi) {
                int n=(lo+hi+1)/2;
                if (Width(left+path.Substring(path.Length-n))<max) lo=n;
                else hi=n-1;
            }
            return left+path.Substring(path.Length-lo);
        }
        public object[] ConvertBack(object value,Type[] types,object parameter,CultureInfo culture)
        { throw new NotSupportedException(); }
    }
}
