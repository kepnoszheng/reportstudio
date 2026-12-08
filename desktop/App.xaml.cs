using System.Windows;

namespace ReportApp;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // 只测一条连接串：--testconn="Oracle|User Id=..;Password=..;Data Source=host:1521/svc"
        var testConn = e.Args.FirstOrDefault(a => a.StartsWith("--testconn=", StringComparison.OrdinalIgnoreCase));
        if (testConn != null)
        {
            var spec = testConn["--testconn=".Length..].Trim('"');
            Task.Run(() => Environment.Exit(CliTools.TestConn(spec)));
            return;
        }

        // 预置数据源：--addsource="名称|类型|连接串"
        var addSrc = e.Args.FirstOrDefault(a => a.StartsWith("--addsource=", StringComparison.OrdinalIgnoreCase));
        if (addSrc != null)
        {
            var spec = addSrc["--addsource=".Length..].Trim('"');
            Task.Run(() => Environment.Exit(CliTools.AddSource(spec)));
            return;
        }

        base.OnStartup(e);
        new MainWindow().Show();
    }
}
