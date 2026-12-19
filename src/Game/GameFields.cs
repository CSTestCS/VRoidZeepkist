using System;
using System.Collections.Generic;
using System.Reflection;

namespace VRoidZeepkist.Game
{
    /// <summary>
    /// Reads game fields by reflection. The reference libraries are "publicized", but at runtime many of
    /// Zeepkist's fields are private, and touching them directly throws FieldAccessException.
    /// Reflection works either way, and a missing field simply reads as null instead of breaking the mod.
    /// </summary>
    public static class GameFields
    {
        const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static readonly Dictionary<(Type, string), FieldInfo> Cache = new Dictionary<(Type, string), FieldInfo>();
        static readonly HashSet<string> Warned = new HashSet<string>();

        public static T Get<T>(object obj, string name)
        {
            if (obj == null) return default;
            if (obj is UnityEngine.Object uo && uo == null) return default;
            var type = obj.GetType();
            if (!Cache.TryGetValue((type, name), out var fi))
            {
                for (var t = type; t != null && fi == null; t = t.BaseType) fi = t.GetField(name, Flags | BindingFlags.DeclaredOnly);
                Cache[(type, name)] = fi;
                if (fi == null && Warned.Add(type.Name + "." + name)) Plugin.Log.LogWarning($"Game field {type.Name}.{name} not found (game update?)");
            }
            if (fi == null) return default;
            try { return fi.GetValue(obj) is T v ? v : default; }
            catch { return default; }
        }
    }
}
