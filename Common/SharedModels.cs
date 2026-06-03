namespace UniversityModels;

public readonly record struct Degree(string Value)
{
    public bool IsNull => Value is null;
    public static Degree Licenta => new("Licență");
    public static Degree Master => new("Master");
}

public readonly record struct Specialty(string Value)
{
    public bool IsNull => Value is null;
    public static Specialty Informatica => new("Informatică");
    public static Specialty InformaticaAplicata => new("Informatică Aplicată");
    public static Specialty InformaticaStiinteEducatiei => new("Informatică Aplicată (ș.e.)");
    public static Specialty DesignJocurilor => new("Design Jocurilor");
}

public enum AttendanceMode
{
    FrecventaRedusa,
    Zi,
}

public enum Language
{
    Ru,
    Ro,
}
