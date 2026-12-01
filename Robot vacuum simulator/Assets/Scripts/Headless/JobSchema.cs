using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace RobotVacuum.Headless
{
    /// <summary>
    /// Strict reading of a job file before Unity's JsonUtility sees it. JsonUtility quietly skips a field it doesn't know,
    /// a value of the wrong type, and a null in a list, so a misspelled section ("configuraton") or "slam": "yes" used to
    /// run on the defaults and report success. This walks the JSON against the job's own classes and refuses:
    /// <list type="bullet">
    /// <item>a field no class has (with a "did you mean" hint). Names starting with '_' are allowed, for notes;</item>
    /// <item>a value of the wrong type: text for a number, a fraction for a whole number, "yes" for true;</item>
    /// <item>null where an object or list belongs, and null entries in a list;</item>
    /// <item>a whole number outside its range, an enum number that names nothing, and the same field given twice.</item>
    /// </list>
    /// It also gives JSON syntax errors with a line and column. The classes are read by reflection with Unity's own
    /// rules (public fields and [SerializeField] fields, not [NonSerialized]), so a new field in the job classes is
    /// accepted with no change here.
    /// </summary>
    public static class JobSchema
    {
        public const int MaxDepth = 64;
        const int MaxErrors = 40;

        /// <summary>Every problem with <paramref name="json"/> as a <paramref name="root"/>. Empty = it reads cleanly.</summary>
        public static List<string> Check(string json, Type root)
        {
            var errors = new List<string>();
            object document;
            try
            {
                document = new Reader(json).ReadDocument();
            }
            catch (FormatException ex)
            {
                errors.Add($"The job file is not valid JSON: {ex.Message}");
                return errors;
            }

            if (!(document is JsonObject))
            {
                errors.Add($"The job file must be one JSON object ({{ ... }}), not {Describe(document)}.");
                return errors;
            }

            int skipped = 0;
            void Report(string message)
            {
                if (errors.Count < MaxErrors) errors.Add(message);
                else skipped++;
            }

            CheckValue(document, root, "", Report, isListEntry: false);
            if (skipped > 0) errors.Add($"... and {skipped} more problem(s) like these.");
            return errors;
        }

        // ---------------------------------------------------------------- the walk

        static void CheckValue(object value, Type type, string path, Action<string> report, bool isListEntry)
        {
            string at = path.Length == 0 ? "The job" : path;

            if (value == JsonNull.Instance)
            {
                if (type == typeof(string)) return;
                if (isListEntry) report($"{at} is null. Remove it, or give a value.");
                else if (IsList(type)) report($"{at} is null. Give a list ([]), or leave the field out to use the default.");
                else if (IsObject(type)) report($"{at} is null. Give an object ({{ ... }}), or leave the field out to use the defaults.");
                else report($"{at} is null. Give {Expected(type)}, or leave the field out to use the default.");
                return;
            }

            if (type == typeof(string))
            {
                if (!(value is string)) report($"{at} should be text in quotes, not {Describe(value)}.");
                return;
            }

            if (type == typeof(bool))
            {
                if (!(value is bool)) report($"{at} should be true or false, not {Describe(value)}.");
                return;
            }

            if (type.IsEnum)
            {
                if (!(value is JsonNumber number) || !number.IsWhole || number.Value < int.MinValue || number.Value > int.MaxValue ||
                    !Enum.IsDefined(type, (int)number.Value))
                    report($"{at} = {Show(value)} is not one of {EnumChoices(type)}.");
                return;
            }

            if (type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte))
            {
                if (!(value is JsonNumber number)) { report($"{at} should be a whole number, not {Describe(value)}."); return; }
                if (!number.IsWhole) { report($"{at} = {number.Text} should be a whole number."); return; }
                double min = type == typeof(long) ? -9007199254740991d : type == typeof(short) ? short.MinValue : type == typeof(byte) ? 0 : int.MinValue;
                double max = type == typeof(long) ? 9007199254740991d : type == typeof(short) ? short.MaxValue : type == typeof(byte) ? 255 : int.MaxValue;
                if (number.Value < min || number.Value > max) report($"{at} = {number.Text} is outside {min:0}-{max:0}.");
                return;
            }

            if (type == typeof(float) || type == typeof(double))
            {
                if (!(value is JsonNumber number)) { report($"{at} should be a number, not {Describe(value)}."); return; }
                if (type == typeof(float) && Math.Abs(number.Value) > float.MaxValue) report($"{at} = {number.Text} is too large.");
                return;
            }

            if (IsList(type))
            {
                if (!(value is List<object> list)) { report($"{at} should be a list ([ ... ]), not {Describe(value)}."); return; }
                Type element = type.IsArray ? type.GetElementType() : type.GetGenericArguments()[0];
                for (int i = 0; i < list.Count; i++) CheckValue(list[i], element, $"{path}[{i}]", report, isListEntry: true);
                return;
            }

            if (IsObject(type))
            {
                if (!(value is JsonObject obj)) { report($"{at} should be an object ({{ ... }}), not {Describe(value)}."); return; }
                var fields = FieldsOf(type);
                var seen = new HashSet<string>();
                foreach (var pair in obj.Members)
                {
                    string childPath = path.Length == 0 ? pair.Key : $"{path}.{pair.Key}";
                    if (!seen.Add(pair.Key)) { report($"{childPath} is given twice."); continue; }
                    if (pair.Key.StartsWith("_", StringComparison.Ordinal)) continue; // a note

                    if (!fields.TryGetValue(pair.Key, out var field))
                    {
                        report(UnknownField(childPath, pair.Key, fields.Keys));
                        continue;
                    }
                    CheckValue(pair.Value, field.FieldType, childPath, report, isListEntry: false);
                }
                return;
            }

            // A type JsonUtility can't read at all: nothing to check against.
        }

        static string UnknownField(string path, string name, IEnumerable<string> known)
        {
            string best = null;
            int bestDistance = int.MaxValue;
            foreach (string candidate in known)
            {
                if (string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase))
                    return $"{path}: unknown field. Did you mean \"{candidate}\"? Field names are case-sensitive.";
                int distance = Distance(name.ToLowerInvariant(), candidate.ToLowerInvariant());
                if (distance < bestDistance) { bestDistance = distance; best = candidate; }
            }

            int allowed = Math.Max(1, Math.Min(3, name.Length / 3));
            string hint = best != null && bestDistance <= allowed ? $" Did you mean \"{best}\"?" : $" Known fields here: {string.Join(", ", known)}.";
            return $"{path}: unknown field.{hint} (Names starting with _ are allowed, for notes.)";
        }

        static int Distance(string a, string b)
        {
            var previous = new int[b.Length + 1];
            var current = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) previous[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                current[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
                }
                var swap = previous; previous = current; current = swap;
            }
            return previous[b.Length];
        }

        // ---------------------------------------------------------------- the classes, as JsonUtility sees them

        static readonly Dictionary<Type, Dictionary<string, FieldInfo>> fieldCache = new Dictionary<Type, Dictionary<string, FieldInfo>>();

        static Dictionary<string, FieldInfo> FieldsOf(Type type)
        {
            lock (fieldCache)
            {
                if (fieldCache.TryGetValue(type, out var cached)) return cached;

                var fields = new Dictionary<string, FieldInfo>();
                for (var t = type; t != null && t != typeof(object) && t != typeof(ValueType); t = t.BaseType)
                {
                    foreach (var field in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        if (field.IsInitOnly || field.IsDefined(typeof(NonSerializedAttribute), false)) continue;
                        if (!field.IsPublic && !field.IsDefined(typeof(SerializeField), false)) continue;
                        if (!fields.ContainsKey(field.Name)) fields.Add(field.Name, field);
                    }
                }
                fieldCache[type] = fields;
                return fields;
            }
        }

        static bool IsList(Type type) =>
            type.IsArray || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>));

        static bool IsObject(Type type) =>
            !type.IsPrimitive && !type.IsEnum && type != typeof(string) && !IsList(type) &&
            (type.IsDefined(typeof(SerializableAttribute), false) || type.Namespace == "UnityEngine");

        static string Expected(Type type) =>
            type == typeof(bool) ? "true or false" :
            type == typeof(float) || type == typeof(double) ? "a number" :
            type.IsEnum ? $"one of {EnumChoices(type)}" : "a whole number";

        static string EnumChoices(Type type)
        {
            var parts = new List<string>();
            foreach (var value in Enum.GetValues(type)) parts.Add($"{Convert.ToInt32(value)} ({value})");
            return string.Join(", ", parts);
        }

        static string Describe(object value) =>
            value == JsonNull.Instance ? "null" :
            value is string text ? $"the text \"{Trim(text)}\"" :
            value is bool flag ? (flag ? "true" : "false") :
            value is JsonNumber number ? $"the number {number.Text}" :
            value is List<object> ? "a list" :
            value is JsonObject ? "an object" : "that";

        static string Show(object value) => value is JsonNumber number ? number.Text : Describe(value);

        static string Trim(string text) => text.Length <= 40 ? text : text.Substring(0, 37) + "...";

        // ---------------------------------------------------------------- a small strict JSON reader

        sealed class JsonObject
        {
            public readonly List<KeyValuePair<string, object>> Members = new List<KeyValuePair<string, object>>();
        }

        sealed class JsonNull
        {
            public static readonly JsonNull Instance = new JsonNull();
        }

        sealed class JsonNumber
        {
            public double Value;
            public string Text;
            public bool IsWhole => Math.Abs(Value) <= 9007199254740991d && Math.Floor(Value) == Value;
        }

        /// <summary>RFC 8259 JSON, nothing more: no comments, no trailing commas, no NaN, depth-limited.</summary>
        sealed class Reader
        {
            readonly string text;
            int position;
            int depth;

            public Reader(string text)
            {
                this.text = text ?? string.Empty;
                if (this.text.Length > 0 && this.text[0] == '﻿') position = 1; // a byte order mark
            }

            public object ReadDocument()
            {
                SkipSpace();
                if (position >= text.Length) throw Error("the file is empty");
                object value = ReadValue();
                SkipSpace();
                if (position < text.Length) throw Error("unexpected text after the end of the job");
                return value;
            }

            object ReadValue()
            {
                SkipSpace();
                if (position >= text.Length) throw Error("the file ends too early");
                char c = text[position];
                switch (c)
                {
                    case '{': return ReadObject();
                    case '[': return ReadArray();
                    case '"': return ReadString();
                    case 't': Expect("true"); return true;
                    case 'f': Expect("false"); return false;
                    case 'n': Expect("null"); return JsonNull.Instance;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber();
                        if (c == 'N' || c == 'I') throw Error("NaN and Infinity aren't allowed in JSON; give a number");
                        if (c == '/') throw Error("comments aren't allowed in JSON (use a field whose name starts with _ for a note)");
                        throw Error($"unexpected character '{Printable(c)}'");
                }
            }

            JsonObject ReadObject()
            {
                Enter();
                var obj = new JsonObject();
                position++; // {
                SkipSpace();
                if (Peek() == '}') { position++; depth--; return obj; }
                while (true)
                {
                    SkipSpace();
                    if (Peek() != '"') throw Error(Peek() == '}' ? "a comma before '}' isn't allowed in JSON" : "expected a field name in quotes");
                    string key = ReadString();
                    SkipSpace();
                    if (Peek() != ':') throw Error($"expected ':' after \"{Trim(key)}\"");
                    position++;
                    obj.Members.Add(new KeyValuePair<string, object>(key, ReadValue()));
                    SkipSpace();
                    char next = Peek();
                    position++;
                    if (next == ',') continue;
                    if (next == '}') break;
                    position--;
                    throw Error("expected ',' or '}'");
                }
                depth--;
                return obj;
            }

            List<object> ReadArray()
            {
                Enter();
                var list = new List<object>();
                position++; // [
                SkipSpace();
                if (Peek() == ']') { position++; depth--; return list; }
                while (true)
                {
                    SkipSpace();
                    if (Peek() == ']') throw Error("a comma before ']' isn't allowed in JSON");
                    list.Add(ReadValue());
                    SkipSpace();
                    char next = Peek();
                    position++;
                    if (next == ',') continue;
                    if (next == ']') break;
                    position--;
                    throw Error("expected ',' or ']'");
                }
                depth--;
                return list;
            }

            string ReadString()
            {
                position++; // "
                var builder = new StringBuilder();
                while (true)
                {
                    if (position >= text.Length) throw Error("a text value is never closed with \"");
                    char c = text[position++];
                    if (c == '"') return builder.ToString();
                    if (c < ' ') { position--; throw Error("a line break or control character inside quotes (write it as \\n)"); }
                    if (c != '\\') { builder.Append(c); continue; }

                    if (position >= text.Length) throw Error("a text value is never closed with \"");
                    char escape = text[position++];
                    switch (escape)
                    {
                        case '"': builder.Append('"'); break;
                        case '\\': builder.Append('\\'); break;
                        case '/': builder.Append('/'); break;
                        case 'b': builder.Append('\b'); break;
                        case 'f': builder.Append('\f'); break;
                        case 'n': builder.Append('\n'); break;
                        case 'r': builder.Append('\r'); break;
                        case 't': builder.Append('\t'); break;
                        case 'u':
                            if (position + 4 > text.Length ||
                                !int.TryParse(text.Substring(position, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                                throw Error("\\u must be followed by 4 hex digits");
                            builder.Append((char)code);
                            position += 4;
                            break;
                        default:
                            position -= 2;
                            throw Error($"'\\{Printable(escape)}' isn't a JSON escape (write a backslash as \\\\)");
                    }
                }
            }

            JsonNumber ReadNumber()
            {
                int start = position;
                if (Peek() == '-') position++;
                if (Peek() == '0') position++;
                else if (IsDigit(Peek())) while (IsDigit(Peek())) position++;
                else throw Error("a number is expected after '-'");

                if (Peek() == '.')
                {
                    position++;
                    if (!IsDigit(Peek())) throw Error("a digit is expected after the decimal point");
                    while (IsDigit(Peek())) position++;
                }
                if (Peek() == 'e' || Peek() == 'E')
                {
                    position++;
                    if (Peek() == '+' || Peek() == '-') position++;
                    if (!IsDigit(Peek())) throw Error("a digit is expected in the exponent");
                    while (IsDigit(Peek())) position++;
                }

                string token = text.Substring(start, position - start);
                if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                    double.IsInfinity(value))
                {
                    position = start;
                    throw Error($"the number {Trim(token)} is too large");
                }
                return new JsonNumber { Value = value, Text = token };
            }

            void Enter()
            {
                if (++depth > MaxDepth) throw Error($"nested more than {MaxDepth} levels deep");
            }

            void Expect(string word)
            {
                if (string.CompareOrdinal(text, position, word, 0, word.Length) != 0)
                    throw Error($"unexpected word (did you mean {word}? true, false and null are lower case, and text needs quotes)");
                position += word.Length;
            }

            char Peek() => position < text.Length ? text[position] : '\0';

            static bool IsDigit(char c) => c >= '0' && c <= '9';

            void SkipSpace()
            {
                while (position < text.Length)
                {
                    char c = text[position];
                    if (c == ' ' || c == '\t' || c == '\n' || c == '\r') position++;
                    else if (c == '/' && position + 1 < text.Length && (text[position + 1] == '/' || text[position + 1] == '*'))
                        throw Error("comments aren't allowed in JSON (use a field whose name starts with _ for a note)");
                    else break;
                }
            }

            static string Printable(char c) => c < ' ' || c > '~' ? $"U+{(int)c:X4}" : c.ToString();

            FormatException Error(string message)
            {
                int line = 1, column = 1;
                for (int i = 0; i < Math.Min(position, text.Length); i++)
                {
                    if (text[i] == '\n') { line++; column = 1; }
                    else column++;
                }
                return new FormatException($"line {line}, column {column}: {message}.");
            }
        }
    }
}
