using System;
using System.IO;

namespace DeathRecapPoster.Tools
{
    // Build step: writes the exe's icon file. Usage: makeicon.exe <out.ico>
    internal static class MakeIcon
    {
        static int Main(string[] args)
        {
            if (args.Length != 1)
            {
                Console.Error.WriteLine("usage: makeicon <out.ico>");
                return 2;
            }
            using (FileStream fs = File.Create(args[0]))
            {
                DeathRecapPoster.AppIcon.WriteIco(fs, new[] { 16, 20, 24, 32, 40, 48, 64, 256 });
            }
            return 0;
        }
    }
}
