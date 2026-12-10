using NeeLaboratory.IO.Search;
using System;
using System.Globalization;

namespace NeeView
{
    public class PageSearchProfile : SearchProfile
    {
        public PageSearchProfile()
        {
            Options.Add(PageSearchPropertyProfiles.Playlist);
            Options.Add(PageSearchPropertyProfiles.Meta);
            Options.Add(PageSearchPropertyProfiles.Rating);
            Options.Add(PageSearchPropertyProfiles.Width);
            Options.Add(PageSearchPropertyProfiles.Height);
            Options.Add(PageSearchPropertyProfiles.Pixels);
            Options.Add(PageSearchPropertyProfiles.Aspect);

            Alias.Add("/playlist", new() { "/p.playlist", "/m.eq", "true" });
            Alias.Add("/title", new() { "/p.meta.title" });
            Alias.Add("/subject", new() { "/p.meta.subject" });
            Alias.Add("/rating", new() { "/p.rating" });
            Alias.Add("/tags", new() { "/p.meta.tags" });
            Alias.Add("/comments", new() { "/p.meta.comments" });
            Alias.Add("/width", new() { "/p.width" });
            Alias.Add("/height", new() { "/p.height" });
            Alias.Add("/pixels", new() { "/p.pixels" });
            Alias.Add("/aspect", new() { "/p.aspect" });
        }
    }

    public static class PageSearchPropertyProfiles
    {
        public static SearchPropertyProfile Playlist { get; } = new SearchPropertyProfile("playlist", BooleanSearchValue.Default);
        public static SearchPropertyProfile Meta { get; } = new SearchPropertyProfile("meta", StringSearchValue.Default);
        public static SearchPropertyProfile Rating { get; } = new SearchPropertyProfile("rating", IntegerSearchValue.Default);
        public static SearchPropertyProfile Width { get; } = new SearchPropertyProfile("width", IntegerSearchValue.Default);
        public static SearchPropertyProfile Height { get; } = new SearchPropertyProfile("height", IntegerSearchValue.Default);
        public static SearchPropertyProfile Pixels { get; } = new SearchPropertyProfile("pixels", IntegerSearchValue.Default);
        public static SearchPropertyProfile Aspect { get; } = new SearchPropertyProfile("aspect", DecimalSearchValue.Default);
    }

    /// <summary>
    /// 検索値：小数。"1.5" のほか "16:9" の比の形式も受け付ける
    /// </summary>
    public class DecimalSearchValue : SearchValue
    {
        public static DecimalSearchValue Default { get; } = new(default);

        private readonly double _value;

        public DecimalSearchValue(double value)
        {
            _value = value;
        }

        public override Type GetValueType()
        {
            return typeof(double);
        }

        public override int CompareTo(SearchValue other)
        {
            return _value.CompareTo(((DecimalSearchValue)other)._value);
        }

        public override SearchValue Parse(string value)
        {
            try
            {
                var tokens = value.Split(':');
                return tokens.Length switch
                {
                    1 => new DecimalSearchValue(ParseDouble(tokens[0])),
                    2 => new DecimalSearchValue(ParseDouble(tokens[0]) / ParseDouble(tokens[1])),
                    _ => throw new FormatException(),
                };
            }
            catch (Exception ex)
            {
                throw new SearchKeywordException($"Decimal parse error: Cannot parse {value}", ex);
            }
        }

        public override string ToString()
        {
            return _value.ToString(CultureInfo.InvariantCulture);
        }

        private static double ParseDouble(string s)
        {
            return double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }
}
