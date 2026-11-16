using System.Collections;
using System.Reflection;
using System.Xml.Linq;
using QuestEditor_Library;
using Verse;

// Every ISaveable that CQF's own XML export writes must emit an element for each loader-visible field.
// A field the ExposeData/DirectXml loader reads but SaveToXElement drops makes exported content silently lossy
// (QuestBookObjective_ThingTarget.targetThingDef, QuestBookObjective_Research.targetResearch).
internal static class SaveXmlCompletenessChecks
{
    private static int defCounter;

    public static void Run()
    {
        Assembly framework = typeof(QuestBookDef).Assembly;
        List<string> problems = new();
        int checkedTypes = 0;
        foreach (Type type in framework.GetTypes().Where(t => !t.IsAbstract && !t.IsGenericTypeDefinition && (typeof(ISaveable).IsAssignableFrom(t) || t == typeof(QuestBookDef))).OrderBy(t => t.FullName))
        {
            object? instance = Create(type, 0);
            if (instance == null) { Console.WriteLine("SKIP (no default ctor) " + type.FullName); continue; }
            Populate(instance, 0);
            XElement xml;
            try
            {
                xml = instance is ISaveable saveable ? saveable.SaveToXElement("x") : (XElement)type.GetMethod("SaveToXElement")!.Invoke(instance, new object[] { "x" })!;
            }
            catch (Exception error) { problems.Add(type.FullName + ": SaveToXElement threw " + (error.InnerException ?? error).GetType().Name); continue; }
            checkedTypes++;
            HashSet<string> written = xml.Elements().Select(e => e.Name.LocalName).ToHashSet();
            foreach (FieldInfo field in LoadedFields(type))
            {
                object? value = field.GetValue(instance);
                if (value == null || written.Contains(field.Name)) continue;
                if (field.Name.ToLowerInvariant().Contains("buffer") || (value is IList { Count: 0 })) continue;
                problems.Add(type.FullName + "." + field.Name + " (" + field.FieldType.Name + ")");
            }
        }
        Console.WriteLine("checked " + checkedTypes + " ISaveable types");
        foreach (string problem in problems) Console.WriteLine("DROPPED " + problem);
        string[] required = { "QuestBookObjective_Building.targetThingDef", "QuestBookObjective_Resource.targetThingDef", "QuestBookObjective_Research.targetResearch" };
        foreach (string r in required)
            if (problems.Any(p => p.Contains(r.Split('.')[0] + "." + r.Split('.')[1])))
                throw new InvalidOperationException("quest book field dropped by SaveToXElement: " + r);
        if (Environment.GetEnvironmentVariable("CQF_STRICT_SAVEXML") == "1" && problems.Count > 0) throw new InvalidOperationException(problems.Count + " dropped fields");
        RoundTrip();
        Console.WriteLine("PASS quest book objectives keep their target defs in SaveToXElement");
    }

    private static void RoundTrip()
    {
        FieldInfo prefs = typeof(Prefs).GetField("data", BindingFlags.Static | BindingFlags.NonPublic)!;
        prefs.SetValue(null, System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(prefs.FieldType));
        ThingDef thing = new() { defName = "CQF_Check_RT_Thing" };
        ResearchProjectDef research = new() { defName = "CQF_Check_RT_Research" };
        QuestBookDef book = new() { defName = "CQF_Check_RT_Book" };
        DefDatabase<ThingDef>.Add(thing);
        DefDatabase<ResearchProjectDef>.Add(research);
        DefDatabase<QuestBookDef>.Add(book);
        QuestBookObjective[] objectives =
        {
            new QuestBookObjective_Building { targetThingDef = thing, targetCount = 4 },
            new QuestBookObjective_Resource { targetThingDef = thing, targetCount = 7 },
            new QuestBookObjective_Research { targetResearch = research },
            new QuestBookObjective_Signal { signal = "sig", targetCount = 2 },
        };
        foreach (QuestBookObjective source in objectives)
        {
            QuestBookObjective back = (QuestBookObjective)typeof(SaveXmlCompletenessChecks).GetMethod(nameof(Load), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(source.GetType()).Invoke(null, new object[] { source.SaveToXElement("li") })!;
            Check(back.GetType() == source.GetType() && back.TargetThingDef == source.TargetThingDef && back.TargetResearch == source.TargetResearch
                && back.TargetCount == source.TargetCount && back.Signal == source.Signal, "objective round-trips through CQF XML: " + source.GetType().Name);
        }
        foreach (Type actionType in new[] { typeof(CQFAction_CompleteQuestBookStep), typeof(CQFAction_FailQuestBookStep) })
        {
            CQFAction_QuestBookStep action = (CQFAction_QuestBookStep)Activator.CreateInstance(actionType)!;
            action.selectedBookDef = book;
            FieldInfo stepField = typeof(CQFAction_QuestBookStep).GetField("stepId", BindingFlags.Instance | BindingFlags.NonPublic)!;
            stepField.SetValue(action, "step_a");
            CQFAction_QuestBookStep back = (CQFAction_QuestBookStep)typeof(SaveXmlCompletenessChecks).GetMethod(nameof(Load), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(actionType).Invoke(null, new object[] { action.SaveToXElement("li") })!;
            Check(back.selectedBookDef == book && (string?)stepField.GetValue(back) == "step_a", "book step action keeps bookDef and stepId: " + actionType.Name);
        }
        CQFAction_EndGame end = new() { message = "bye" };
        Check(Load<CQFAction_EndGame>(end.SaveToXElement("li")).message == "bye", "EndGame keeps message");
    }

    private static T Load<T>(XElement xml)
    {
        xml.Attribute("Class")?.Remove(); // GenTypes only sees mod assemblies the game loaded; the concrete type is the generic argument
        System.Xml.XmlDocument doc = new();
        doc.LoadXml(xml.ToString());
        T result = DirectXmlToObject.ObjectFromXml<T>(doc.DocumentElement!, false);
        DirectXmlCrossRefLoader.ResolveAllWantedCrossReferences(FailMode.LogErrors);
        return result;
    }

    private static void Check(bool passed, string name)
    {
        if (!passed) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
    }

    private static IEnumerable<FieldInfo> LoadedFields(Type type)
    {
        for (Type? t = type; t != null && t != typeof(object) && t != typeof(Def); t = t.BaseType)
            foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (!f.IsDefined(typeof(UnsavedAttribute)) && !f.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute)) && !f.IsInitOnly && (f.IsPublic || f.IsFamily || f.IsAssembly || f.IsFamilyOrAssembly))
                    yield return f;
    }

    private static object? Create(Type type, int depth)
    {
        try
        {
            if (type == typeof(string)) return "s";
            if (type.IsAbstract || type.IsInterface) return null;
            if (type.IsValueType) return Activator.CreateInstance(type);
            object? o = Activator.CreateInstance(type, true);
            if (o is Def def) def.defName = "CQF_Check_" + defCounter++;
            return o;
        }
        catch { return null; }
    }

    private static void Populate(object o, int depth)
    {
        foreach (FieldInfo f in LoadedFields(o.GetType()))
        {
            try { object? v = Sample(f.FieldType, depth); if (v != null) f.SetValue(o, v); } catch { }
        }
    }

    private static object? Sample(Type t, int depth)
    {
        if (t == typeof(string)) return "sample";
        if (t == typeof(int)) return 3;
        if (t == typeof(float)) return 2.5f;
        if (t == typeof(bool)) return true;
        if (t.IsEnum) return Enum.GetValues(t).Cast<object>().Last();
        if (typeof(Def).IsAssignableFrom(t)) return Create(t, depth);
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
        {
            if (depth >= 3) return null;
            IList list = (IList)Activator.CreateInstance(t)!;
            Type item = t.GetGenericArguments()[0];
            object? element = Sample(item, depth + 1);
            if (element == null && !item.IsAbstract && !item.IsInterface) element = Create(item, depth + 1);
            if (element != null) { if (!item.IsValueType && !typeof(Def).IsAssignableFrom(item) && item != typeof(string)) Populate(element, depth + 1); list.Add(element); }
            return list;
        }
        if (t.IsValueType || t.IsAbstract || t.IsInterface || depth >= 3 || t.Namespace?.StartsWith("QuestEditor_Library") != true) return null;
        object? nested = Create(t, depth + 1);
        if (nested != null) Populate(nested, depth + 1);
        return nested;
    }
}
