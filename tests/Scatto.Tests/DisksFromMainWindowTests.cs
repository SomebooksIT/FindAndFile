using System.Windows;

namespace Scatto.Tests;

/// <summary>La finestra "Dischi" chiamata da quella principale.</summary>
public partial class MainWindowTests
{
    [TestMethod]
    public Task TheDisksWindowOpensOnRequestAndOnlyOnce() => WithWindow(async (window, folder, pane) =>
    {
        Assert.IsNull(window.Disks);
        Click(window.DisksButton);
        var disks = window.Disks!;
        await Until(() => disks.DiskList.Items.Count > 0);
        Click(window.DisksButton);
        Assert.AreSame(disks, window.Disks);

        await window.OpenFromDisksAsync(Path.Combine(folder.Path, "altra"));
        Assert.AreEqual(Path.Combine(folder.Path, "altra"), pane.Folder);

        disks.Close();
        Assert.IsNull(window.Disks);
        Click(window.DisksButton);
        Assert.AreNotSame(disks, window.Disks);
        window.Hide(); // chiudere l'app la nasconde soltanto
        Assert.IsNull(window.Disks, "non deve restare da sola sullo schermo");
        window.Show();
    });
}
