using System.Collections.Immutable;

namespace MockCohort.Plan;

public static class MockTopics
{
    private static readonly ImmutableArray<ThesisTitle> Works =
    [
        new(
            Ro: "Dezvoltarea unei aplicații web despre",
            Ru: "Разработка веб-приложения про",
            En: "Development of a web application about"),
        new(
            Ro: "Dezvoltarea unei aplicații mobile despre",
            Ru: "Разработка мобильного приложения про",
            En: "Development of a mobile application about"),
        new(
            Ro: "Proiectarea unei baze de date despre",
            Ru: "Проектирование базы данных про",
            En: "Design of a database about"),
        new(
            Ro: "Analiza datelor despre",
            Ru: "Анализ данных про",
            En: "Analysis of data about"),
        new(
            Ro: "Crearea unui joc educativ despre",
            Ru: "Создание обучающей игры про",
            En: "Creation of an educational game about"),
    ];

    private static readonly ImmutableArray<ThesisTitle> Subjects =
    [
        new(
            Ro: "evidența borcanelor cu dulceață",
            Ru: "учёт банок с вареньем",
            En: "counting jam jars"),
        new(
            Ro: "programul unei grădini zoologice",
            Ru: "расписание зоопарка",
            En: "the schedule of a zoo"),
        new(
            Ro: "colecția de timbre vechi",
            Ru: "коллекцию старых марок",
            En: "a collection of old stamps"),
        new(
            Ro: "îngrijirea cactușilor de apartament",
            Ru: "уход за домашними кактусами",
            En: "the care of indoor cacti"),
        new(
            Ro: "traseele melcilor de curse",
            Ru: "маршруты гоночных улиток",
            En: "the routes of racing snails"),
        new(
            Ro: "inventarul unui magazin de umbrele",
            Ru: "инвентарь магазина зонтов",
            En: "the inventory of an umbrella shop"),
        new(
            Ro: "rețetele bunicii",
            Ru: "бабушкины рецепты",
            En: "grandmother's recipes"),
        new(
            Ro: "prognoza vremii pe Lună",
            Ru: "прогноз погоды на Луне",
            En: "the weather forecast on the Moon"),
        new(
            Ro: "orarul trenurilor de jucărie",
            Ru: "расписание игрушечных поездов",
            En: "the timetable of toy trains"),
        new(
            Ro: "biblioteca unui far",
            Ru: "библиотеку маяка",
            En: "the library of a lighthouse"),
        new(
            Ro: "recunoașterea norilor după formă",
            Ru: "распознавание облаков по форме",
            En: "recognising clouds by shape"),
        new(
            Ro: "concursul de castele de nisip",
            Ru: "конкурс песочных замков",
            En: "a sandcastle contest"),
    ];

    private static readonly ImmutableArray<string> Technologies =
    [
        "C#",
        "Python",
        "Rust",
        "Java",
        "Kotlin",
        "TypeScript",
    ];

    public static ThesisTitle Create(DeterministicRandom random)
    {
        var work = random.Pick(Works);
        var subject = random.Pick(Subjects);
        var technology = random.Pick(Technologies);
        return new(
            Ro: $"{work.Ro} {subject.Ro} în {technology}",
            Ru: $"{work.Ru} {subject.Ru} на {technology}",
            En: $"{work.En} {subject.En} in {technology}");
    }
}
