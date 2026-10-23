using System;
using System.Collections;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace Alvoxa
{
    /// <summary>
    /// The engine speaks newline-delimited JSON, so we need one reader and one
    /// writer. Both come from the framework itself (System.Web.Extensions) -
    /// no package, nothing to install alongside the exe.
    ///
    /// The engine never uses Unicode escapes (json.dumps(..., ensure_ascii=False)),
    /// and never should we either: the reader copes with both forms.
    /// </summary>
    public static class Json
    {
        private static readonly JavaScriptSerializer Serializer = new JavaScriptSerializer
        {
            MaxJsonLength = 32 * 1024 * 1024
        };

        private static readonly object Gate = new object();

        public static object Parse(string text)
        {
            lock (Gate)
            {
                return Serializer.DeserializeObject(text);
            }
        }

        public static string Write(object value)
        {
            lock (Gate)
            {
                return Serializer.Serialize(value);
            }
        }

        // -- reading -----------------------------------------------------

        public static Dictionary<string, object> Obj(object value)
        {
            return value as Dictionary<string, object>;
        }

        public static Dictionary<string, object> Obj(Dictionary<string, object> d, string key)
        {
            return d == null ? null : Obj(d.ContainsKey(key) ? d[key] : null);
        }

        public static List<object> Arr(object value)
        {
            var list = value as List<object>;
            if (list != null)
            {
                return list;
            }
            var array = value as Array;
            if (array != null)
            {
                var outList = new List<object>();
                foreach (var item in array)
                {
                    outList.Add(item);
                }
                return outList;
            }
            return null;
        }

        public static List<object> Arr(Dictionary<string, object> d, string key)
        {
            return d == null || !d.ContainsKey(key) ? null : Arr(d[key]);
        }

        public static string Str(object value, string fallback = "")
        {
            if (value == null)
            {
                return fallback;
            }
            var text = value as string;
            if (text != null)
            {
                return text;
            }
            // numbers and booleans arrive as boxed primitives from time to time
            try
            {
                return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch
            {
                return fallback;
            }
        }

        public static double Num(object value, double fallback = 0.0)
        {
            if (value == null)
            {
                return fallback;
            }
            try
            {
                return Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch
            {
                return fallback;
            }
        }

        public static int Int(object value, int fallback = 0)
        {
            return (int)Math.Round(Num(value, fallback), MidpointRounding.AwayFromZero);
        }

        public static bool Flag(object value, bool fallback = false)
        {
            if (value == null)
            {
                return fallback;
            }
            if (value is bool)
            {
                return (bool)value;
            }
            return Str(value, fallback ? "true" : "false")
                .Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        public static string Get(Dictionary<string, object> d, string key, string fallback = "")
        {
            return d == null || !d.ContainsKey(key) ? fallback : Str(d[key], fallback);
        }

        public static double GetNum(Dictionary<string, object> d, string key, double fallback = 0.0)
        {
            return d == null || !d.ContainsKey(key) ? fallback : Num(d[key], fallback);
        }

        public static int GetInt(Dictionary<string, object> d, string key, int fallback = 0)
        {
            return d == null || !d.ContainsKey(key) ? fallback : Int(d[key], fallback);
        }

        public static bool GetFlag(Dictionary<string, object> d, string key, bool fallback = false)
        {
            return d == null || !d.ContainsKey(key) ? fallback : Flag(d[key], fallback);
        }

        // Command replies arrive as a plain object. Reading one field out of
        // them is the single most common thing a page does, so the same four
        // readers exist for that shape too.
        public static string Get(object value, string key, string fallback = "")
        {
            return Get(Obj(value), key, fallback);
        }

        public static double GetNum(object value, string key, double fallback = 0.0)
        {
            return GetNum(Obj(value), key, fallback);
        }

        public static int GetInt(object value, string key, int fallback = 0)
        {
            return GetInt(Obj(value), key, fallback);
        }

        public static bool GetFlag(object value, string key, bool fallback = false)
        {
            return GetFlag(Obj(value), key, fallback);
        }

        public static List<object> Arr(object value, string key)
        {
            return Arr(Obj(value), key);
        }

        // -- writing -----------------------------------------------------

        /// <summary>A mutable dictionary for building a request body.</summary>
        public static Dictionary<string, object> New()
        {
            return new Dictionary<string, object>();
        }

        public static Dictionary<string, object> New(object[] pairs)
        {
            var map = new Dictionary<string, object>();
            if (pairs == null)
            {
                return map;
            }
            for (var i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[Convert.ToString(pairs[i])] = pairs[i + 1];
            }
            return map;
        }

        /// <summary>An array, as JavaScriptSerializer expects it.</summary>
        public static ArrayList Arr()
        {
            return new ArrayList();
        }
    }
}
