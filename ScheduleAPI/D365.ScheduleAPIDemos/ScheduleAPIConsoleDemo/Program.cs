using Microsoft.Xrm.Tooling.Connector;
using System;
using System.Configuration;

namespace ScheduleAPIConsoleDemo
{
    internal class Program
    {
        static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--help")
            {
                Console.WriteLine("Usage: ScheduleAPIConsoleDemo.exe [--experimental-v3]");
                Console.WriteLine("Default: bulk V2, contour and deliberate PSS error demos. Enter RUN V3 to also include V3.");
                Console.WriteLine("--experimental-v3 runs only the separate V3 demo.");
                return 0;
            }
            var experimental = args.Length == 1 && args[0] == "--experimental-v3";
            if (args.Length != 0 && !experimental)
            {
                Console.Error.WriteLine("Unknown arguments. Use --help.");
                return 1;
            }
            string url = ConfigurationManager.AppSettings.Get("d365URL");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var environment) ||
                environment.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(environment.UserInfo) ||
                !string.IsNullOrEmpty(environment.Query) || !string.IsNullOrEmpty(environment.Fragment))
            {
                Console.Error.WriteLine("Set d365URL in local.config to a valid HTTPS Dataverse environment URL.");
                return 1;
            }
            Console.WriteLine($"Target: {environment.GetLeftPart(UriPartial.Authority)}");
            Console.WriteLine("These demos change data and retain demo projects. Use a non-production environment.");
            Console.WriteLine("Sign in as an interactive user with a Microsoft Project license. Application users are unsupported.");
            if (!experimental)
            {
                Console.WriteLine("The final demo deliberately fails a schedule operation to demonstrate the PSS Error Log.");
            }
            Console.Write(experimental ? "Type RUN to run V3 only: " :
                "Type RUN for the default demos, or RUN V3 to also include the optional V3 demos: ");
            if (!TrySelectRun(Console.ReadLine(), out var includeV3))
            {
                Console.WriteLine("Cancelled; no connection or data changes attempted.");
                return 0;
            }
            string conn = $@"
                AuthType=OAuth;
                url={environment.AbsoluteUri};
                LoginPrompt=Auto;
                ClientId=51f81489-12ee-4a9e-aaae-a2591f45987d;
                RedirectUri=app://58145B91-0C36-4500-8554-080854F2AC97";

            try
            {
                using (var svc = new CrmServiceClient(conn))
                {
                    if (!svc.IsReady)
                    {
                        Console.Error.WriteLine($"Dataverse connection failed: {svc.LastCrmError}");
                        return 1;
                    }
                    if (experimental)
                    {
                        Demos.ExecuteExperimentalV3(svc);
                    }
                    else
                    {
                        Demos.Execute(svc);
                        if (includeV3)
                        {
                            Demos.ExecuteExperimentalV3(svc);
                        }
                        Demos.ExecutePssErrorDemo(svc);
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"{ex.GetType().Name}: {ex.Message}");
                Console.Error.WriteLine("Demo stopped. Inspect the printed project/OperationSet IDs before retrying.");
                return 1;
            }
        }

        internal static bool TrySelectRun(string selection, out bool includeV3)
        {
            includeV3 = selection == "RUN V3";
            return selection == "RUN" || includeV3;
        }
    }
}