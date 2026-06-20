namespace Common;

public readonly record struct TempDirectory(string Path) : IDisposable
{
    public override string ToString() => Path;
    public static implicit operator string(TempDirectory self) => self.Path;
    public static TempDirectory Create(string path)
    {
        Directory.CreateDirectory(path);
        return new(path);
    }
    public void Dispose()
    {
        Directory.Delete(Path);
    }
}

