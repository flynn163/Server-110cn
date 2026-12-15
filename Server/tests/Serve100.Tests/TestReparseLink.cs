namespace Serve100.Tests;

// Windows without SeCreateSymbolicLinkPrivilege can still create a real NTFS
// junction. Keep the reparse point on the exact path inspected by the guard.
// The fallback exercises rejection before open, not file symlink traversal.
internal sealed class TestReparseLink : IDisposable
{
    private readonly string _path;
    private readonly bool _directory;
    private TestReparseLink(string path,bool directory)=>(_path,_directory)=(path,directory);

    internal static async Task<TestReparseLink> Create(string path,string target,string root,bool directory=false)
    {
        string allowed=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))+Path.DirectorySeparatorChar;
        path=Path.GetFullPath(path);target=Path.GetFullPath(target);
        Check.True(path.StartsWith(allowed,StringComparison.OrdinalIgnoreCase)
            &&target.StartsWith(allowed,StringComparison.OrdinalIgnoreCase),"Test link must stay in its sandbox");
        string actual=OperatingSystem.IsWindows()?@"\\?\"+path:path;
        string original=OperatingSystem.IsWindows()?@"\\?\"+target:target;
        try
        {
            if(directory)Directory.CreateSymbolicLink(actual,original);
            else File.CreateSymbolicLink(actual,original);
        }
        catch(IOException error) when(OperatingSystem.IsWindows()&&(error.HResult&0xffff)==1314)
        {
            string folder=directory?target:Path.Combine(allowed,"junction-"+Guid.NewGuid().ToString("N"));
            await ServerLoggingTests.CreateJunction(path,folder,allowed);
            Console.WriteLine("Reparse fixture uses an NTFS junction (no symlink privilege): "+Path.GetFileName(path));
            directory=true;
        }
        Check.True((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0);
        return new(path,directory);
    }

    public void Dispose()
    {
        Check.True((File.GetAttributes(_path)&FileAttributes.ReparsePoint)!=0);
        if(_directory)Directory.Delete(_path);
        else File.Delete(_path);
    }
}
