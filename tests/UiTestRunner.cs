// .NET Framework console host. Only the UI mode resolves NinjaTrader references.
using System;
using System.IO;
using System.Linq;
using System.Reflection;

public static class UiTestRunner
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            if(args.Length!=3)return 2;
            string bin=Path.GetFullPath(args[0]);
            AppDomain.CurrentDomain.AssemblyResolve+=(sender,e)=>{
                string name=new AssemblyName(e.Name).Name;
                if(name!="NinjaTrader.Core"&&name!="NinjaTrader.Gui")return null;
                return Assembly.LoadFrom(Path.Combine(bin,name+".dll"));
            };
            var assembly=Assembly.LoadFrom(Path.GetFullPath(args[1]));
            if(args[2].StartsWith("--tour=",StringComparison.Ordinal))
            {
                assembly.GetType("Tour",true).GetMethod("Render").Invoke(null,new object[]{args[2].Substring(7)});
                return 0;
            }
            var expected=File.ReadAllLines(args[2]);
            var suites=new[]{"BulkUiTests","UiTestsWp1","UiTestsWp2","UiTestsWp3"};
            var cases=suites.SelectMany(suite=>assembly.GetType(suite,true)
                .GetMethods(BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly)
                .Where(m=>m.ReturnType==typeof(void)&&m.GetParameters().Length==0&&!m.Name.StartsWith("<")))
                .ToDictionary(m=>m.DeclaringType.Name+"."+m.Name);
            if(expected.Length==0||expected.Distinct().Count()!=expected.Length||expected.Length!=cases.Count||
                suites.Any(s=>!expected.Any(n=>n.StartsWith(s+".")))||expected.Any(n=>!cases.ContainsKey(n)))return 3;
            int pass=0,fail=0;
            foreach(var name in expected)
            {
                try{cases[name].Invoke(null,null);pass++;Console.WriteLine("PASS "+name);}
                catch(TargetInvocationException ex)
                {
                    fail++;Console.WriteLine("FAIL "+name);
                    Console.Error.WriteLine(name+" "+(ex.InnerException??ex));
                }
            }
            Console.WriteLine("TOTAL pass="+pass+" fail="+fail);
            return fail==0&&pass>0?0:1;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 2;}
    }
}
