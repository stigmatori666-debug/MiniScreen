using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace MiniScreen.Core;

public static class Modules
{
    /// <summary>Создаёт по одному экземпляру каждого класса, реализующего T.</summary>
    public static List<T> Load<T>()
    {
        var result = new List<T>();
        foreach (var type in Assembly.GetExecutingAssembly().GetTypes()
                     .Where(t => typeof(T).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface))
        {
            try { result.Add((T)Activator.CreateInstance(type)!); }
            catch (Exception e) { Console.Error.WriteLine($"Модуль {type.Name} не загрузился: {e.Message}"); }
        }
        return result;
    }
}
