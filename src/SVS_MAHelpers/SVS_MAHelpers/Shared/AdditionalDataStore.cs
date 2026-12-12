#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;

namespace SVS_MAHelpers
{
    /// <summary>
    /// Soft bridge to SVS_AdditionalSaveData (GUID DS27.SVS.AdditionalData),
    /// so small mod state lives in its sidecar <c>mod_&lt;save&gt;.json</c> and
    /// the main save file is never touched. Everything is reflection and
    /// optional: without the plugin every call reports unavailable and the
    /// caller keeps its session-only behaviour.
    /// <para>
    /// Storage is the plugin's global string map: one value per category/key.
    /// Failed lookups are retried at most every few seconds, which keeps a
    /// missing plugin from rescanning the assembly list on every query.
    /// </para>
    /// </summary>
    public static class AdditionalDataStore
    {
        // BepInEx GUID of SVS_AdditionalSaveData (verified in the shipped DLL).
        internal const string PluginGuid = "DS27.SVS.AdditionalData";

        private const string TypeName = "AdditionalSaveData.AdditionalData";
        private static readonly object _gate = new();
        private static Type? _type;
        private static MethodInfo? _add;
        private static MethodInfo? _get;
        private static MethodInfo? _remove;
        private static MethodInfo? _keys;
        private static object? _stringType;
        private static DateTime _retryUtc;

        public static bool Available => Resolve() != null;

        public static bool TrySetString(string category, string key, string value)
        {
            if (Resolve() == null || _add == null) return false;
            try
            {
                _add.Invoke(null, new object?[] { category, key, value, _stringType });
                return true;
            }
            catch { return false; }
        }

        public static string GetString(string category, string key)
            => TryGetString(category, key, out string value) ? value : "";

        public static bool TryGetString(string category, string key, out string value)
        {
            value = "";
            if (Resolve() == null || _get == null) return false;
            try
            {
                value = _get.Invoke(null, new object?[] { category, key }) as string ?? "";
                return true;
            }
            catch { return false; }
        }

        public static void RemoveValue(string category, string key) => TryRemoveString(category, key);

        public static bool TryRemoveString(string category, string key)
        {
            if (Resolve() == null || _remove == null) return false;
            try
            {
                _remove.Invoke(null, new object?[] { category, key, _stringType });
                return true;
            }
            catch { return false; }
        }

        public static List<string> GetKeys(string category)
            => TryGetKeys(category, out var keys) ? keys : new List<string>();

        public static bool TryGetKeys(string category, out List<string> keys)
        {
            keys = new List<string>();
            if (Resolve() == null || _keys == null) return false;
            try
            {
                keys = _keys.Invoke(null, new object?[] { category, _stringType })
                    as List<string> ?? new List<string>();
                return true;
            }
            catch { return false; }
        }

        private static Type? Resolve()
        {
            lock (_gate)
            {
                if (_type != null) return _type;
                if (DateTime.UtcNow < _retryUtc) return null;
                _retryUtc = DateTime.UtcNow.AddSeconds(5);

                try
                {
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        var type = asm.GetType(TypeName, false);
                        if (type == null) continue;

                        var enumType = type.GetNestedType("DataType", BindingFlags.Public);
                        var add = type.GetMethod("AddGlobalData", BindingFlags.Public | BindingFlags.Static);
                        var get = type.GetMethod("GetGlobalDataString", BindingFlags.Public | BindingFlags.Static);
                        var keys = type.GetMethod("GetGlobalKeyNamesFromCategory", BindingFlags.Public | BindingFlags.Static)
                            ?? type.GetMethod("GetGlobalKeyNamesFromCategories", BindingFlags.Public | BindingFlags.Static);
                        if (enumType == null || add == null || get == null || keys == null) continue;

                        _stringType = Enum.Parse(enumType, "StringValue");
                        _add = add;
                        _get = get;
                        _keys = keys;
                        _remove = type.GetMethod("RemoveGlobalDataValue", BindingFlags.Public | BindingFlags.Static);
                        _type = type;
                        return _type;
                    }
                }
                catch { }
                return null;
            }
        }
    }
}
