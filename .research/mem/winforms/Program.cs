using System.Drawing;
using System.Windows.Forms;

var icon = new NotifyIcon
{
    Icon = SystemIcons.Application,
    Visible = true,
    Text = "memtest"
};
var ctx = new ApplicationContext();
Application.Run(ctx);
