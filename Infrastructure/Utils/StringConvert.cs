using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace JacRed.Infrastructure.Utils
{
    public static class StringConvert
    {
        #region FindStartText
        public static string FindStartText(string data, string end, string start = null)
        {
            try
            {
                return data.Substring(0, data.IndexOf(end));
            }
            catch
            {
                return null;
            }
        }
        #endregion

        #region FindLastText
        public static string FindLastText(string data, string start, string end = null)
        {
            try
            {
                string res = data.Substring(data.IndexOf(start));
                if (end == null)
                    return res;

                return FindStartText(res, end);
            }
            catch
            {
                return null;
            }
        }
        #endregion

        #region Remove
        public static string Remove(string data, string start, string end)
        {
            try
            {
                for (int i = 0; i < 10; i++)
                {
                    int startIndex = data.IndexOf(start);
                    if (startIndex == 0)
                        break;


                    int endIndex = data.IndexOf(end);
                    if (endIndex == 0)
                    {
                        data = data.Remove(startIndex);
                        break;
                    }

                    data = data.Remove(startIndex, (endIndex - startIndex));
                }

                return data;
            }
            catch
            {
                return data;
            }
        }
        #endregion


        #region SearchName
        /// <summary>
        /// Cyrillic letters outside the Russian alphabet, lower case, and the Russian letters they are
        /// written with on Russian trackers. SearchName used to drop them: "Сәке" became "ске" and found
        /// "Подслушано в Рыбинске", while the release is "Саке".
        /// </summary>
        static readonly Dictionary<char, string> NonRussianCyrillic = new()
        {
            // Ukrainian, Belarusian
            ['і'] = "и", ['ї'] = "и", ['є'] = "е", ['ґ'] = "г", ['ў'] = "у",
            // Kazakh, Tatar, Bashkir, Kyrgyz, Tajik, Uzbek, Yakut, Chuvash, Mongolian
            ['ә'] = "а", ['ӑ'] = "а", ['ӓ'] = "а", ['ғ'] = "г", ['ҕ'] = "г", ['қ'] = "к", ['ҡ'] = "к",
            ['ң'] = "н", ['ҥ'] = "н", ['ө'] = "о", ['ӧ'] = "о", ['ү'] = "у", ['ұ'] = "у", ['ӯ'] = "у",
            ['ӱ'] = "у", ['ӳ'] = "у", ['һ'] = "х", ['ҳ'] = "х", ['ӣ'] = "и", ['ӗ'] = "е", ['җ'] = "ж",
            ['ҙ'] = "з", ['ҫ'] = "с", ['ҷ'] = "ч", ['ӹ'] = "ы",
            // Udmurt, Mari, Moldovan Cyrillic: a Russian letter with a mark, as its decomposed form gives
            ['ӛ'] = "а", ['ӫ'] = "о", ['ӂ'] = "ж", ['ӝ'] = "ж", ['ӟ'] = "з", ['ӥ'] = "и", ['ӭ'] = "э", ['ӵ'] = "ч",
            // Bulgarian, Macedonian stress marks; pre-1918 Russian spelling
            ['ѐ'] = "е", ['ѝ'] = "и", ['ѣ'] = "е", ['ѳ'] = "ф", ['ѵ'] = "и", ['ѷ'] = "и",
            // Serbian, Macedonian
            ['ј'] = "й", ['љ'] = "ль", ['њ'] = "нь", ['ћ'] = "ч", ['ђ'] = "дж", ['џ'] = "дж",
            ['ѓ'] = "г", ['ќ'] = "к", ['ѕ'] = "дз",
        };

        static string ToRussianLetters(string val)
        {
            StringBuilder sb = null;
            for (int i = 0; i < val.Length; i++)
            {
                if (NonRussianCyrillic.TryGetValue(val[i], out string ru))
                    (sb ??= new StringBuilder(val.Length).Append(val, 0, i)).Append(ru);
                else
                    sb?.Append(val[i]);
            }

            return sb?.ToString() ?? val;
        }

        public static string SearchName(string val)
        {
            if (string.IsNullOrWhiteSpace(val))
                return null;

            val = Regex.Replace(ToRussianLetters(val.ToLower()), "[^a-zA-Zа-яА-Я0-9Ёё]+", "").Replace("ё", "е").Replace("щ", "ш");
            if (string.IsNullOrWhiteSpace(val))
                return null;

            return val;
        }
        #endregion
    }
}
