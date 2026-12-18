using System.Collections.Immutable;
using System.Diagnostics;

namespace MockCohort.Plan;

/// <summary>
/// The surnames are made up from vegetables, animals and the like,
/// so that no combination is the name of a real student or teacher.
/// </summary>
public static class MockNames
{
    private readonly record struct NamePart(string Ro, string Ru);

    private static readonly ImmutableArray<NamePart> StudentSurnames =
    [
        new("Zmeurescu", "Змеуреску"),
        new("Castravețeanu", "Кастравецяну"),
        new("Dovlecescu", "Довлеческу"),
        new("Ghiocelescu", "Гиочелеску"),
        new("Licuriceanu", "Ликуричану"),
        new("Morcovescu", "Морковеску"),
        new("Ciupercaru", "Чуперкару"),
        new("Vrăbiescu", "Врэбиеску"),
        new("Broscuțeanu", "Броскуцяну"),
        new("Nucșoreanu", "Нукшоряну"),
        new("Norișoreanu", "Норишоряну"),
        new("Pisicescu", "Писическу"),
        new("Bostăneanu", "Бостэняну"),
        new("Cireșescu", "Чирешеску"),
        new("Fluturașu", "Флутурашу"),
        new("Umbreluță", "Умбрелуцэ"),
        new("Pătrunjelescu", "Пэтрунжелеску"),
        new("Căpșuneanu", "Кэпшуняну"),
        new("Stridiescu", "Стридиеску"),
        new("Melcușoru", "Мелкушору"),
        new("Veverițeanu", "Веверицяну"),
        new("Gutuiescu", "Гутуеску"),
        new("Păpădianu", "Пэпэдиану"),
        new("Curcubeanu", "Куркубяну"),
        new("Mămăligescu", "Мэмэлигеску"),
        new("Brânzoianu", "Брынзояну"),
        new("Covrigescu", "Ковригеску"),
        new("Ursulețeanu", "Урсулецяну"),
        new("Ceainicescu", "Чайническу"),
        new("Ghemotoceanu", "Гемоточану"),
        new("Trifoiescu", "Трифоеску"),
        new("Furnicescu", "Фурническу"),
        new("Greierescu", "Грейереску"),
        new("Lingurescu", "Лингуреску"),
        new("Țestoseanu", "Цестосяну"),
        new("Șoricelescu", "Шоричелеску"),
    ];

    private static readonly ImmutableArray<NamePart> StudentFirstNames =
    [
        new("Ion", "Ион"),
        new("Ana", "Ана"),
        new("Andrei", "Андрей"),
        new("Maria", "Мария"),
        new("Vasile", "Василе"),
        new("Elena", "Елена"),
        new("Mihail", "Михаил"),
        new("Irina", "Ирина"),
        new("Nicolae", "Николае"),
        new("Natalia", "Наталия"),
        new("Pavel", "Павел"),
        new("Cristina", "Кристина"),
        new("Victor", "Виктор"),
        new("Olga", "Ольга"),
        new("Dumitru", "Думитру"),
        new("Daniela", "Даниела"),
        new("Alexandru", "Александру"),
        new("Tatiana", "Татьяна"),
        new("Tudor", "Тудор"),
        new("Valentina", "Валентина"),
        new("Grigore", "Григоре"),
        new("Corina", "Корина"),
        new("Radu", "Раду"),
        new("Iana", "Яна"),
    ];

    public static readonly ImmutableArray<Person> Supervisors =
    [
        new("Bufnițescu", "Andrei", "Буфницеску", "Андрей"),
        new("Cucuveanu", "Elena", "Кукувяну", "Елена"),
        new("Barzescu", "Victor", "Барзеску", "Виктор"),
        new("Pinguineanu", "Maria", "Пингвиняну", "Мария"),
        new("Delfinescu", "Pavel", "Дельфинеску", "Павел"),
        new("Caracatițeanu", "Irina", "Каракатицяну", "Ирина"),
    ];

    public static readonly Person DepartmentHead = new(
        "Elefantescu",
        "Nicolae",
        "Элефантеску",
        "Николае");

    public static int MaxStudentCount => StudentSurnames.Length * StudentFirstNames.Length;

    /// <summary>
    /// All names are different, and surnames repeat only after each one was used.
    /// </summary>
    public static Person[] CreateStudents(DeterministicRandom random, int count)
    {
        Debug.Assert(count <= MaxStudentCount);

        var surnames = random.Shuffle(StudentSurnames);
        var firstNames = random.Shuffle(StudentFirstNames);
        var ret = new Person[count];
        for (int i = 0; i < count; i++)
        {
            var round = i / surnames.Length;
            var surname = surnames[i % surnames.Length];
            var firstName = firstNames[(i + round) % firstNames.Length];
            ret[i] = new(
                Surname: surname.Ro,
                FirstName: firstName.Ro,
                SurnameRu: surname.Ru,
                FirstNameRu: firstName.Ru);
        }
        Debug.Assert(ret.Distinct().Count() == count);
        return ret;
    }
}
