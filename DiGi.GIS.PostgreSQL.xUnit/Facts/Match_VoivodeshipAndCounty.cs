using DiGi.GIS.PostgreSQL.Enums;
using System.Collections.Generic;

namespace DiGi.GIS.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that every voivodeship and the counties that share a name (or a code prefix) with another unit are matched by their TERYT code, on the real BDL unit identifiers.
        /// <para>A name suffix used to be accepted unit by unit, so dolnośląskie took the ŚLĄSKIE unit, opolskie the MAŁOPOLSKIE one and pomorskie the ZACHODNIOPOMORSKIE one; a county name or a TERYT code compared with the prefix of a BDL identifier took 14 counties to a unit elsewhere. The identifier of a BDL unit and a TERYT code are different code spaces: the voivodeship is the identifier's digits 3-4, the county its digits 8-9.</para>
        /// </summary>
        [Fact]
        public void Match_VoivodeshipAndCounty()
        {
            List<BDL.Classes.Unit> units =
            [
                new BDL.Classes.Unit { id = "000000000000", name = "POLSKA", level = 0 },
                new BDL.Classes.Unit { id = "010000000000", name = "MAKROREGION POŁUDNIOWY", level = 1 },
                new BDL.Classes.Unit { id = "020000000000", name = "MAKROREGION PÓŁNOCNO-ZACHODNI", level = 1 },
                new BDL.Classes.Unit { id = "030000000000", name = "MAKROREGION POŁUDNIOWO-ZACHODNI", level = 1 },
                new BDL.Classes.Unit { id = "040000000000", name = "MAKROREGION PÓŁNOCNY", level = 1 },
                new BDL.Classes.Unit { id = "050000000000", name = "MAKROREGION CENTRALNY", level = 1 },
                new BDL.Classes.Unit { id = "060000000000", name = "MAKROREGION WSCHODNI", level = 1 },
                new BDL.Classes.Unit { id = "070000000000", name = "MAKROREGION WOJEWÓDZTWO MAZOWIECKIE", level = 1 },
                new BDL.Classes.Unit { id = "011200000000", name = "MAŁOPOLSKIE", level = 2 },
                new BDL.Classes.Unit { id = "012400000000", name = "ŚLĄSKIE", level = 2 },
                new BDL.Classes.Unit { id = "020800000000", name = "LUBUSKIE", level = 2 },
                new BDL.Classes.Unit { id = "023000000000", name = "WIELKOPOLSKIE", level = 2 },
                new BDL.Classes.Unit { id = "023200000000", name = "ZACHODNIOPOMORSKIE", level = 2 },
                new BDL.Classes.Unit { id = "030200000000", name = "DOLNOŚLĄSKIE", level = 2 },
                new BDL.Classes.Unit { id = "031600000000", name = "OPOLSKIE", level = 2 },
                new BDL.Classes.Unit { id = "040400000000", name = "KUJAWSKO-POMORSKIE", level = 2 },
                new BDL.Classes.Unit { id = "042200000000", name = "POMORSKIE", level = 2 },
                new BDL.Classes.Unit { id = "042800000000", name = "WARMIŃSKO-MAZURSKIE", level = 2 },
                new BDL.Classes.Unit { id = "051000000000", name = "ŁÓDZKIE", level = 2 },
                new BDL.Classes.Unit { id = "052600000000", name = "ŚWIĘTOKRZYSKIE", level = 2 },
                new BDL.Classes.Unit { id = "060600000000", name = "LUBELSKIE", level = 2 },
                new BDL.Classes.Unit { id = "061800000000", name = "PODKARPACKIE", level = 2 },
                new BDL.Classes.Unit { id = "062000000000", name = "PODLASKIE", level = 2 },
                new BDL.Classes.Unit { id = "071400000000", name = "MAZOWIECKIE", level = 2 },
                new BDL.Classes.Unit { id = "011210000000", name = "REGION MAŁOPOLSKIE", level = 3 },
                new BDL.Classes.Unit { id = "012410000000", name = "REGION ŚLĄSKIE", level = 3 },
                new BDL.Classes.Unit { id = "020810000000", name = "REGION LUBUSKIE", level = 3 },
                new BDL.Classes.Unit { id = "023010000000", name = "REGION WIELKOPOLSKIE", level = 3 },
                new BDL.Classes.Unit { id = "030210000000", name = "REGION DOLNOŚLĄSKIE", level = 3 },
                new BDL.Classes.Unit { id = "031610000000", name = "REGION OPOLSKIE", level = 3 },
                new BDL.Classes.Unit { id = "040410000000", name = "REGION KUJAWSKO-POMORSKIE", level = 3 },
                new BDL.Classes.Unit { id = "042210000000", name = "REGION POMORSKIE", level = 3 },
                new BDL.Classes.Unit { id = "051010000000", name = "REGION ŁÓDZKIE", level = 3 },
                new BDL.Classes.Unit { id = "060610000000", name = "REGION LUBELSKIE", level = 3 },
                new BDL.Classes.Unit { id = "061810000000", name = "REGION PODKARPACKIE", level = 3 },
                new BDL.Classes.Unit { id = "062010000000", name = "REGION PODLASKIE", level = 3 },
                new BDL.Classes.Unit { id = "071410000000", name = "REGION WARSZAWSKI STOŁECZNY", level = 3 },
                new BDL.Classes.Unit { id = "071420000000", name = "REGION MAZOWIECKI REGIONALNY", level = 3 },
                new BDL.Classes.Unit { id = "011212000000", name = "PODREGION KRAKOWSKI", level = 4 },
                new BDL.Classes.Unit { id = "011212400000", name = "PODREGION TARNOWSKI", level = 4 },
                new BDL.Classes.Unit { id = "012414400000", name = "PODREGION BIELSKI", level = 4 },
                new BDL.Classes.Unit { id = "020811300000", name = "PODREGION GORZOWSKI", level = 4 },
                new BDL.Classes.Unit { id = "020811400000", name = "PODREGION ZIELONOGÓRSKI", level = 4 },
                new BDL.Classes.Unit { id = "023015700000", name = "PODREGION KALISKI", level = 4 },
                new BDL.Classes.Unit { id = "023015900000", name = "PODREGION LESZCZYŃSKI", level = 4 },
                new BDL.Classes.Unit { id = "023016000000", name = "PODREGION PILSKI", level = 4 },
                new BDL.Classes.Unit { id = "023016100000", name = "PODREGION POZNAŃSKI", level = 4 },
                new BDL.Classes.Unit { id = "030210300000", name = "PODREGION WAŁBRZYSKI", level = 4 },
                new BDL.Classes.Unit { id = "030210400000", name = "PODREGION WROCŁAWSKI", level = 4 },
                new BDL.Classes.Unit { id = "031613100000", name = "PODREGION NYSKI", level = 4 },
                new BDL.Classes.Unit { id = "031613200000", name = "PODREGION OPOLSKI", level = 4 },
                new BDL.Classes.Unit { id = "040410600000", name = "PODREGION BYDGOSKO-TORUŃSKI", level = 4 },
                new BDL.Classes.Unit { id = "040410700000", name = "PODREGION GRUDZIĄDZKI", level = 4 },
                new BDL.Classes.Unit { id = "042214000000", name = "PODREGION GDAŃSKI", level = 4 },
                new BDL.Classes.Unit { id = "051011700000", name = "PODREGION PIOTRKOWSKI", level = 4 },
                new BDL.Classes.Unit { id = "060610900000", name = "PODREGION BIALSKI", level = 4 },
                new BDL.Classes.Unit { id = "060611000000", name = "PODREGION CHEŁMSKO-ZAMOJSKI", level = 4 },
                new BDL.Classes.Unit { id = "060611100000", name = "PODREGION LUBELSKI", level = 4 },
                new BDL.Classes.Unit { id = "060611200000", name = "PODREGION PUŁAWSKI", level = 4 },
                new BDL.Classes.Unit { id = "061813300000", name = "PODREGION KROŚNIEŃSKI", level = 4 },
                new BDL.Classes.Unit { id = "062013800000", name = "PODREGION ŁOMŻYŃSKI", level = 4 },
                new BDL.Classes.Unit { id = "071413000000", name = "PODREGION WARSZAWSKI ZACHODNI", level = 4 },
                new BDL.Classes.Unit { id = "071422600000", name = "PODREGION OSTROŁĘCKI", level = 4 },
                new BDL.Classes.Unit { id = "011212402000", name = "Powiat brzeski", level = 5 },
                new BDL.Classes.Unit { id = "012414402000", name = "Powiat bielski", level = 5 },
                new BDL.Classes.Unit { id = "020811301000", name = "Powiat gorzowski", level = 5 },
                new BDL.Classes.Unit { id = "020811402000", name = "Powiat krośnieński", level = 5 },
                new BDL.Classes.Unit { id = "023015717000", name = "Powiat ostrowski", level = 5 },
                new BDL.Classes.Unit { id = "023015905000", name = "Powiat grodziski", level = 5 },
                new BDL.Classes.Unit { id = "023016125000", name = "Powiat średzki", level = 5 },
                new BDL.Classes.Unit { id = "030210308000", name = "Powiat kłodzki", level = 5 },
                new BDL.Classes.Unit { id = "030210319000", name = "Powiat świdnicki", level = 5 },
                new BDL.Classes.Unit { id = "030210363000", name = "Powiat m. Wałbrzych do 2002", level = 5 },
                new BDL.Classes.Unit { id = "030210365000", name = "Powiat m. Wałbrzych od 2013", level = 5 },
                new BDL.Classes.Unit { id = "030210418000", name = "Powiat średzki", level = 5 },
                new BDL.Classes.Unit { id = "031613101000", name = "Powiat brzeski", level = 5 },
                new BDL.Classes.Unit { id = "031613209000", name = "Powiat opolski", level = 5 },
                new BDL.Classes.Unit { id = "040410603000", name = "Powiat bydgoski", level = 5 },
                new BDL.Classes.Unit { id = "040410704000", name = "Powiat chełmiński", level = 5 },
                new BDL.Classes.Unit { id = "042214010000", name = "Powiat nowodworski", level = 5 },
                new BDL.Classes.Unit { id = "051011716000", name = "Powiat tomaszowski", level = 5 },
                new BDL.Classes.Unit { id = "060610901000", name = "Powiat bialski", level = 5 },
                new BDL.Classes.Unit { id = "060611006000", name = "Powiat krasnostawski", level = 5 },
                new BDL.Classes.Unit { id = "060611018000", name = "Powiat tomaszowski", level = 5 },
                new BDL.Classes.Unit { id = "060611117000", name = "Powiat świdnicki", level = 5 },
                new BDL.Classes.Unit { id = "060611212000", name = "Powiat opolski", level = 5 },
                new BDL.Classes.Unit { id = "061813307000", name = "Powiat krośnieński", level = 5 },
                new BDL.Classes.Unit { id = "062013803000", name = "Powiat bielski", level = 5 },
                new BDL.Classes.Unit { id = "071413005000", name = "Powiat grodziski", level = 5 },
                new BDL.Classes.Unit { id = "071413014000", name = "Powiat nowodworski", level = 5 },
                new BDL.Classes.Unit { id = "071422616000", name = "Powiat ostrowski", level = 5 }
            ];

            GIS.Classes.StatisticalUnit? rootStatisticalUnit = GIS.Create.StatisticalUnit(units);
            Assert.NotNull(rootStatisticalUnit);

            List<(string Code, string Name, string UnitCode)> voivodeships =
            [
                ("02", "dolnośląskie", "030200000000"),
                ("04", "kujawsko-pomorskie", "040400000000"),
                ("06", "lubelskie", "060600000000"),
                ("08", "lubuskie", "020800000000"),
                ("10", "łódzkie", "051000000000"),
                ("12", "małopolskie", "011200000000"),
                ("14", "mazowieckie", "071400000000"),
                ("16", "opolskie", "031600000000"),
                ("18", "podkarpackie", "061800000000"),
                ("20", "podlaskie", "062000000000"),
                ("22", "pomorskie", "042200000000"),
                ("24", "śląskie", "012400000000"),
                ("26", "świętokrzyskie", "052600000000"),
                ("28", "warmińsko-mazurskie", "042800000000"),
                ("30", "wielkopolskie", "023000000000"),
                ("32", "zachodniopomorskie", "023200000000")
            ];

            foreach ((string code, string name, string unitCode) in voivodeships)
            {
                Assert.Equal(unitCode, Query.Match(rootStatisticalUnit, name, code, AdministrativeArealType.Voivodeship)?.Code);
                Assert.Equal(unitCode, Query.Match(rootStatisticalUnit, null, code, AdministrativeArealType.Voivodeship)?.Code);
                Assert.Equal(unitCode, Query.Match(rootStatisticalUnit, name, null, AdministrativeArealType.Voivodeship)?.Code);
            }

            List<(string Code, string Name, string UnitCode)> counties =
            [
                ("0208", "kłodzki", "030210308000"),
                ("0218", "średzki", "030210418000"),
                ("0265", "Wałbrzych", "030210365000"),
                ("0404", "chełmiński", "040410704000"),
                ("0606", "krasnostawski", "060611006000"),
                ("0612", "opolski", "060611212000"),
                ("0617", "świdnicki", "060611117000"),
                ("0618", "tomaszowski", "060611018000"),
                ("1405", "grodziski", "071413005000"),
                ("1414", "nowodworski", "071413014000"),
                ("1416", "ostrowski", "071422616000"),
                ("1601", "brzeski", "031613101000"),
                ("1807", "krośnieński", "061813307000"),
                ("2003", "bielski", "062013803000")
            ];

            foreach ((string code, string name, string unitCode) in counties)
            {
                Assert.Equal(unitCode, Query.Match(rootStatisticalUnit, name, code, AdministrativeArealType.County)?.Code);
                Assert.Equal(unitCode, Query.Match(rootStatisticalUnit, null, code, AdministrativeArealType.County)?.Code);
            }
        }

        /// <summary>
        /// Verifies that when no unit carries the TERYT code, the name is looked for only in the voivodeship the code names, and matches nothing rather than a same-named unit elsewhere.
        /// <para>The identifiers are made up: two gminas and two counties of one name in two voivodeships, the other voivodeship's listed first.</para>
        /// </summary>
        [Fact]
        public void Match_NameWithinVoivodeship()
        {
            List<BDL.Classes.Unit> units =
            [
                new BDL.Classes.Unit { id = "000000000000", name = "POLSKA", level = 0 },
                new BDL.Classes.Unit { id = "011200000000", name = "MAŁOPOLSKIE", level = 2 },
                new BDL.Classes.Unit { id = "071400000000", name = "MAZOWIECKIE", level = 2 },
                new BDL.Classes.Unit { id = "011212401000", name = "Powiat testowy", level = 5 },
                new BDL.Classes.Unit { id = "071422601000", name = "Powiat testowy", level = 5 },
                new BDL.Classes.Unit { id = "011212401012", name = "Testowo", level = 6 },
                new BDL.Classes.Unit { id = "071422601012", name = "Testowo", level = 6 }
            ];

            GIS.Classes.StatisticalUnit? rootStatisticalUnit = GIS.Create.StatisticalUnit(units);
            Assert.NotNull(rootStatisticalUnit);

            Assert.Equal("071422601012", Query.Match(rootStatisticalUnit, "Testowo", "1401999", AdministrativeArealType.Municipality)?.Code);
            Assert.Equal("071422601000", Query.Match(rootStatisticalUnit, "testowy", "1499", AdministrativeArealType.County)?.Code);

            Assert.Null(Query.Match(rootStatisticalUnit, "Testowo", "2401999", AdministrativeArealType.Municipality));
            Assert.Null(Query.Match(rootStatisticalUnit, "testowy", "2499", AdministrativeArealType.County));
        }
    }
}
