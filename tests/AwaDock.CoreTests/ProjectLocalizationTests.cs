using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class ProjectLocalizationTests
{
    static readonly string[] Keys =
    [
        "titlebar.project.title", "titlebar.project.recent", "titlebar.project.recent.short",
        "project.switcher.title", "project.switcher.sub", "project.switcher.add", "project.switcher.add.title",
        "project.switcher.close", "project.switcher.current", "project.switcher.section.pinned",
        "project.switcher.section.recent", "project.switcher.empty.title", "project.switcher.empty.sub",
        "project.switcher.missing", "project.switcher.pin", "project.switcher.pin.title",
        "project.switcher.unpin", "project.switcher.unpin.title", "project.switcher.rename",
        "project.switcher.rename.title", "project.switcher.rename.placeholder", "project.switcher.rename.save",
        "project.switcher.rename.cancel", "project.switcher.folder", "project.switcher.folder.title",
        "project.switcher.remove", "project.switcher.remove.title",
        "sidebar.project.current", "sidebar.project.missing", "sidebar.project.switch.title",
        "sidebar.project.pin.title", "sidebar.project.unpin.title", "sidebar.project.new.title",
        "sidebar.project.empty", "sidebar.project.empty.action", "sidebar.project.add", "sidebar.project.add.title",
        "sidebar.project.unregistered", "stage.empty.addProject",
        "toast.project.pickUnsupported", "toast.project.pickFailed", "toast.project.switched",
        "toast.project.sessionOpened", "toast.project.removed", "toast.project.pinned", "toast.project.unpinned",
        "toast.project.renamed", "toast.project.nameEmpty", "toast.project.openFolderUnsupported",
        "toast.project.folderMissing", "toast.project.folderOpened",
    ];

    [Theory]
    [MemberData(nameof(KeysData))]
    public void ProjectKeys_ExistInBothLanguages_AndTranslate(string key)
    {
        Assert.True(Localization.HasKey(key, Localization.ZhCn), "missing zh key: " + key);
        Assert.True(Localization.HasKey(key, Localization.EnUs), "missing en key: " + key);
        string zh = Localization.T(key, Localization.ZhCn);
        string en = Localization.T(key, Localization.EnUs);
        Assert.False(string.IsNullOrWhiteSpace(zh));
        Assert.False(string.IsNullOrWhiteSpace(en));
        Assert.NotEqual(zh, en);
    }

    public static System.Collections.Generic.IEnumerable<object[]> KeysData()
    {
        foreach (string key in Keys) yield return new object[] { key };
    }
}
