using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PipingSpecPlugin.Spec;
using Xunit;

namespace PipingSpecPlugin.Tests;

public class SpecificationAccuracyTests
{
    // Measured records from the active DWG: pipe 476, bend 10D9E,
    // bolt set of connector 259D and instrument 3928.
    [Theory]
    [InlineData("5", false)]
    [InlineData("0.1968503937", true)]
    public void WallThicknessIsComparedInPhysicalUnits(string imperialWall, bool sameWall)
    {
        var metric = Pipe(1, "200");
        metric.PartSizeLongDesc = "Труба 89x5п ГОСТ 8732-2025/В 09Г2С ГОСТ 8731-2025";
        metric.NominalDiameter = "80";
        metric.DesignStd = "ГОСТ 8732-2025";
        metric.Material = "09Г2С";
        metric.WallThickness = "5";
        metric.LinearWeight = "10.358";
        var imperial = metric.Clone();
        imperial.PnPID = 2;
        imperial.Length = "100";
        imperial.LengthUnit = "in";
        imperial.WallThickness = imperialWall;

        var straight = new SpecRowBuilder().Build(new[] { metric, imperial });
        Assert.Equal(sameWall ? 1 : 2, straight.Count);
        imperial.PnPClassName = "PipeBend";
        imperial.PartSizeLongDesc = "Гиб трубы 89x5";
        var folded = new SpecRowBuilder(new() { IncludePipeBendsAsPipe = true, Topology = Graph() })
            .Build(new[] { metric, imperial });
        Assert.Equal(sameWall ? 1 : 2, folded.Count);
        Assert.Equal(sameWall ? 2.8 : 0.2, Assert.Single(folded, row => row.Name == metric.PartSizeLongDesc).Qty);
    }

    [Theory]
    [InlineData("0.453429", "KG", 0.675)]
    [InlineData("0.453429", "KG/M", 0.675)]
    [InlineData("0.6", "KG", 0.6)]
    public void LiveBendMassChecksUnitsAndRecognizesTheUnconvertedPlantWeight(
        string weight, string weightUnit, double expected)
    {
        var bend = Bend(2);
        bend.Length = "325.66370614359175";
        bend.Weight = weight;
        bend.WeightUnit = weightUnit;
        bend.LinearWeight = "1.3923223603999024";
        bend.LinearWeightUnit = "LB/FT";
        var row = Assert.Single(new SpecRowBuilder().Build(new[] { bend }));
        Assert.Equal(expected, row.Weight);
    }

    [Fact]
    public void LiveBendWithAlreadyConvertedLinearMassRepairsStaleTotal()
    {
        // 118F3: the current linear mass is metric, the stored total still
        // reflects the old unconverted value.
        var bend = Bend(2);
        bend.Length = "341.3716694115407";
        bend.Weight = "0.475299";
        bend.WeightUnit = "kg";
        bend.LinearWeight = "2.072";
        bend.LinearWeightUnit = "кг/м";
        var row = Assert.Single(new SpecRowBuilder().Build(new[] { bend }));
        Assert.Equal(0.707, row.Weight);
    }

    [Fact]
    public void BendWithUnknownNominalDiameterKeepsItsOwnLength()
    {
        var pipe = Pipe(1);
        pipe.NominalDiameter = "";
        var bend = Bend(2);
        bend.NominalDiameter = "не указано";
        var rows = new SpecRowBuilder(new() { IncludePipeBendsAsPipe = true, Topology = Graph() })
            .Build(new[] { pipe, bend });
        Assert.Equal(1, Assert.Single(rows, row => row.Name == pipe.PartSizeLongDesc).Qty);
        Assert.Equal(0.5, Assert.Single(rows, row => row.Name == bend.PartSizeLongDesc).Qty);
    }

    [Fact]
    public void PipeWithInvalidLinearUnitUsesItsValidTotalMass()
    {
        var pipe = Pipe(1, "2000");
        pipe.Weight = "20";
        pipe.LinearWeightUnit = "invalid";
        var builder = new SpecRowBuilder();
        var row = Assert.Single(builder.Build(new[] { pipe }));
        Assert.Equal(10, row.Weight);
        Assert.Contains(builder.ReviewItems, item => item.Reason.Contains("полная масса"));
    }

    [Theory]
    [InlineData("4", null, 4)]
    [InlineData(null, "4", 4)]
    public void BoltSetUsesItsExplicitBoltCountBeforeGenericQuantity(
        string numberInSet, string numBolts, int expected)
    {
        var bolt = PartPropertyReader.Build(1, new Dictionary<string, string>
        {
            ["PnPClassName"] = "BoltSet", ["PartCategory"] = "Fasteners",
            ["PartSizeLongDesc"] = "Крепежный комплект АМ16х90",
            ["NumberInSet"] = numberInSet, ["NumBolts"] = numBolts, ["Quantity"] = "1",
        });
        Assert.Equal(expected, Assert.Single(new SpecRowBuilder().Build(new[] { bolt })).Qty);
    }

    [Theory]
    [InlineData("Instruments")]
    [InlineData("Miscellaneous")]
    public void ExclusionRecognizesLiveInstrumentEvenWithWrongCatalogueCategory(string category)
    {
        var instrument = new PartRecord
        {
            PnPID = 1, PnPClassName = "Instrument", PartCategory = category,
            PartSizeLongDesc = "Датчик давления, фланцевый, DN 25, PN 16, C",
        };
        var builder = new SpecRowBuilder(new() { ExcludeValvesAndInstruments = true });
        Assert.Empty(builder.Build(new[] { instrument }));
        Assert.Empty(builder.ReviewItems);
    }

    [Fact]
    public void NewAndExistingSettingsExcludeValvesAndInstrumentsByDefault()
    {
        Assert.True(new PipingSpecPlugin.Settings.PluginSettings().ExcludeValvesAndInstruments);
        var existing = System.Text.Json.JsonSerializer.Deserialize<PipingSpecPlugin.Settings.PluginSettings>("{}");
        Assert.True(existing.ExcludeValvesAndInstruments);
        var enabledForOutput = System.Text.Json.JsonSerializer.Deserialize<PipingSpecPlugin.Settings.PluginSettings>(
            "{\"ExcludeValvesAndInstruments\":false}");
        Assert.False(enabledForOutput.ExcludeValvesAndInstruments);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SpecOptionFiltersValvesAndBothInstrumentCategories(bool exclude)
    {
        var records = new[]
        {
            Pipe(1),
            new PartRecord { PnPID = 2, PartCategory = "Valves", PartSizeLongDesc = "Valve", Weight = "1" },
            new PartRecord { PnPID = 3, PartCategory = "Instrument", PartSizeLongDesc = "Gauge", Weight = "1" },
            new PartRecord { PnPID = 4, PnPClassName = "Instrument", PartSizeLongDesc = "Transmitter", Weight = "1" },
            new PartRecord { PnPID = 5, PartCategory = "PipeSpecialties", PartSizeLongDesc = "Strainer", Weight = "1" },
        };
        var builder = new SpecRowBuilder(new() { ExcludeValvesAndInstruments = exclude });
        var rows = builder.Build(records);
        Assert.Contains(rows, row => row.Category == "Pipe");
        Assert.Contains(rows, row => row.Category == "PipeSpecialties");
        Assert.Equal(exclude ? 2 : 5, rows.Count);
        Assert.Empty(builder.ReviewItems);
    }

    [Fact] public void EmptyAndMissingDesignStandardUseSameProcurementGroup()
    {
        var a=Pipe(1,"1001");a.DesignStd=null;a.CompatibleStandard="ГОСТ 8732";
        var b=Pipe(2,"1001");b.DesignStd=" ";b.CompatibleStandard="ГОСТ 8732";
        Assert.Equal(2.1,Assert.Single(new SpecRowBuilder().Build(new[]{a,b})).Qty);
    }
    [Fact] public void ManyFoldedBendsDoNotAddPhantomDecimetre()
    {
        var records=new List<PartRecord>{Pipe(1)};
        var graph=new Dictionary<int,List<int>>();
        for(int id=2;id<=1001;id++)
        {
            var bend=Bend(id);bend.Length="300";
            records.Add(bend);graph[id]=new(){1};
        }
        var options=new SpecBuilderOptions{IncludePipeBendsAsPipe=true,Topology=graph};
        Assert.Equal(301,Assert.Single(new SpecRowBuilder(options).Build(records)).Qty);
    }
    [Theory]
    [InlineData("1000", "1.1")]
    [InlineData("1100", "1.3")]
    [InlineData("12300", "13.6")]
    [InlineData("10000", "11")]
    public void TenPercentReserveRoundsUpToOneDecimal(string millimetres, string expected)
    {
        var row=Assert.Single(new SpecRowBuilder().Build(new[]{Pipe(1,millimetres)}));
        var value=row.Note.Split("с учетом 10% запаса: ")[1].Split(" м")[0];
        // Same separator as the «Кол.» column (InvariantCulture point), whatever the OS culture.
        Assert.DoesNotContain(",",value);
        Assert.Equal(decimal.Parse(expected,CultureInfo.InvariantCulture),decimal.Parse(value,CultureInfo.InvariantCulture));
    }
    [Fact] public void NoStatusPickerOptionSelectsNullAndEmptyStatuses()
    {
        var a=Pipe(1); a.Status=null; var b=Pipe(2); b.Status="";
        var opts=new SpecBuilderOptions{Statuses=new[]{SpecConstants.NullStatus}};
        Assert.Equal(2,Assert.Single(new SpecRowBuilder(opts).Build(new[]{a,b,Pipe(3)})).Qty);
    }
    [Fact] public void BoltSetWithEmptyCategoryKeepsEveryBolt()
    {
        var parts = new[]{new PartRecord{PnPID=1,PnPClassName="BoltSet",Quantity="8"},
                          new PartRecord{PnPID=2,PnPClassName="BoltSet",Quantity="4"}};
        Assert.Equal(12,Assert.Single(new SpecRowBuilder().Build(parts)).Qty);
        Assert.Contains(ProjectFacts.From(parts).Categories,c=>c.key=="Fasteners");
    }

    [Theory] [InlineData("furlong")] [InlineData("unknown")]
    public void UnknownLengthUnitCannotSilentlyBecomeMillimetres(string unit)
    {
        // No longer aborts the spec: the pipe is left out of the main
        // section (never read as mm) and listed for review instead.
        var p=Pipe(1);p.LengthUnit=unit;
        var builder=new SpecRowBuilder();
        Assert.Empty(builder.Build(new[]{p}));
        Assert.Contains(builder.ReviewItems,i=>i.Reason.Contains("единица длины")&&i.PnPID==1);
    }
    static PartRecord Pipe(int id, string length = "1000") => new()
    {
        PnPID = id, PartCategory = "Pipe", PnPClassName = "Pipe",
        PartSizeLongDesc = "Pipe DN100", NominalDiameter = "100", NominalUnit = "mm",
        Length = length, LengthUnit = "mm", Material = "Steel", LineNumberTag = "L1",
        Status = "New", LinearWeight = "10", WeightUnit = "KG", LinearWeightUnit = "KG/M"
    };
    static PartRecord Bend(int id)
    {
        var p = Pipe(id, "500"); p.PnPClassName = "PipeBend"; p.PartSizeLongDesc = "Bend DN100";
        return p;
    }
    static Dictionary<int, List<int>> Graph() => new() { [1] = new() {2}, [2] = new() {1} };

    // The bug: with «Учитывать изгибы как трубу» off, bends whose catalogue
    // PartCategory was "Pipe" landed in «Трубы» in metres, while bends
    // authored as "Fittings" landed in «Детали трубопроводов» in pieces.
    // Now every bend is a piping detail counted in pieces.
    [Theory] [InlineData("Pipe")] [InlineData("Fittings")] [InlineData(null)]
    public void BendsWithoutFoldingAreFittingsCountedInPieces(string catalogueCategory)
    {
        var a=Bend(2); a.PartCategory=catalogueCategory;
        var b=Bend(3); b.PartCategory=catalogueCategory; b.Length="1500";
        var rows=new SpecRowBuilder(new SpecBuilderOptions{Topology=Graph()}).Build(new[]{Pipe(1),a,b});
        var bendRow=Assert.Single(rows,r=>r.Name=="Bend DN100");
        Assert.Equal("Fittings",bendRow.Category);
        Assert.Equal("шт.",bendRow.Unit);
        Assert.Equal(2,bendRow.Qty);
        var pipeRow=Assert.Single(rows,r=>r.Category=="Pipe");
        Assert.Equal(1,pipeRow.Qty);
    }

    [Fact] public void BendWithoutFoldingPassesPickerChipOfItsCatalogueCategory()
    {
        // Picker offers only the "Pipe" chip (no real fittings in project);
        // the bend must still reach the spec, as a fitting.
        var opts=new SpecBuilderOptions{Categories=new[]{"Pipe"}};
        var row=Assert.Single(new SpecRowBuilder(opts).Build(new[]{Bend(2)}));
        Assert.Equal("Fittings",row.Category); Assert.Equal(1,row.Qty);
    }

    [Fact] public void UnfoldedBendWithFoldingOnKeepsPipeBehaviour()
    {
        // No topology neighbour → nothing to fold into; option ON keeps the
        // historical behaviour (catalogue "Pipe" → metres).
        var opts=new SpecBuilderOptions{IncludePipeBendsAsPipe=true,Topology=new Dictionary<int,List<int>>()};
        var row=Assert.Single(new SpecRowBuilder(opts).Build(new[]{Bend(2)}));
        Assert.Equal("Pipe",row.Category); Assert.Equal("м",row.Unit); Assert.Equal(.5,row.Qty);
    }

    [Fact] public void RepeatBuildPreservesInputAndResult()
    {
        var extras = new Dictionary<int, double> { [1] = .5 };
        var builder = new SpecRowBuilder(new() {ExtraPipeMetres = extras});
        Assert.Equal(1.5, Assert.Single(builder.Build(new[]{Pipe(1)})).Qty);
        Assert.Equal(1.5, Assert.Single(builder.Build(new[]{Pipe(1)})).Qty);
        Assert.Equal(.5, extras[1]);
    }

    [Theory] [InlineData("0,3", "m", .3)] [InlineData("0.3", "m", .3)]
    [InlineData("12", "in", .4)] [InlineData("1", "ft", .4)]
    public void LengthUnitsAndDecimalSeparators(string length, string unit, double expected)
    {
        var p = Pipe(1, length); p.LengthUnit = unit;
        Assert.Equal(expected, Assert.Single(new SpecRowBuilder().Build(new[]{p})).Qty);
    }

    [Fact] public void ManySegmentsDoNotAddPhantomDecimetre()
    {
        var rows = Enumerable.Range(1, 10000).Select(id => Pipe(id, "100"));
        Assert.Equal(1000, Assert.Single(new SpecRowBuilder().Build(rows)).Qty);
    }

    [Fact] public void ImperialLinearWeightUsesItsOwnUnit()
    {
        var p = Pipe(1); p.LinearWeight = "10"; p.LinearWeightUnit = "LB/FT";
        Assert.Equal(14.882, Assert.Single(new SpecRowBuilder().Build(new[]{p})).Weight);
    }

    [Fact] public void PipeMassIsWeightedByLength()
    {
        var a = Pipe(1); var b = Pipe(2, "3000"); b.LinearWeight = "20";
        Assert.Equal(17.5, Assert.Single(new SpecRowBuilder().Build(new[]{a,b})).Weight);
    }

    [Fact] public void BoltMassIsWeightedByPieces()
    {
        var a = new PartRecord {PnPID=1, PartCategory="Fasteners", PartSizeLongDesc="Bolt", Quantity="4", Weight="4"};
        var b = new PartRecord {PnPID=2, PartCategory="Fasteners", PartSizeLongDesc="Bolt", Quantity="12", Weight="24"};
        var row = Assert.Single(new SpecRowBuilder().Build(new[]{a,b}));
        Assert.Equal(16, row.Qty); Assert.Equal(1.75, row.Weight);
    }

    [Theory] [InlineData("Infinity")] [InlineData("NaN")] [InlineData("1.5")] [InlineData("-2")] [InlineData("0")]
    public void InvalidPieceCountCannotBecomeSuccessfulDocument(string quantity)
    {
        var p = new PartRecord {PnPID=1,PartCategory="Fasteners",Quantity=quantity};
        var builder = new SpecRowBuilder();
        Assert.Empty(builder.Build(new[]{p}));
        Assert.Contains(builder.ReviewItems, i => i.Reason.Contains("Некорректное количество"));
    }

    [Fact] public void FilteredBendDoesNotDonateLength()
    {
        var bend = Bend(2); bend.Status = "Existing";
        var opts = new SpecBuilderOptions {Statuses=new[]{"New"}, IncludePipeBendsAsPipe=true, Topology=Graph()};
        Assert.Equal(1, Assert.Single(new SpecRowBuilder(opts).Build(new[]{Pipe(1),bend})).Qty);
    }

    [Fact] public void FilteredPipeDoesNotLoseSelectedBend()
    {
        var pipe = Pipe(1); pipe.Status = "Existing";
        var opts = new SpecBuilderOptions {Statuses=new[]{"New"}, IncludePipeBendsAsPipe=true, Topology=Graph()};
        var row = Assert.Single(new SpecRowBuilder(opts).Build(new[]{pipe,Bend(2)}));
        Assert.Equal(.5, row.Qty); Assert.Equal("Bend DN100",row.Name);
    }

    [Fact] public void ConnectorCanBeTraversedEvenWhenCategoryIsFiltered()
    {
        var connector = new PartRecord {PnPID=3,PnPClassName="P3dConnector"};
        var opts = new SpecBuilderOptions {Categories=new[]{"Pipe"},IncludePipeBendsAsPipe=true,
            Topology=new Dictionary<int,List<int>>{[2]=new(){3},[3]=new(){1,2}}};
        Assert.Equal(1.5, Assert.Single(new SpecRowBuilder(opts).Build(new[]{Pipe(1),Bend(2),connector})).Qty);
    }

    [Theory] [InlineData("diameter")] [InlineData("line")] [InlineData("material")]
    [InlineData("drawing")] [InlineData("wall")]
    public void BendCannotBecomeAnotherProcurementItem(string difference)
    {
        var pipe=Pipe(1); var bend=Bend(2);
        if(difference=="diameter") bend.NominalDiameter="50";
        if(difference=="line") bend.LineNumberTag="L2";
        if(difference=="material") bend.Material="Stainless";
        if(difference=="drawing") bend.SourceDwgPath="other.dwg";
        if(difference=="wall") bend.WallThickness="8";
        Assert.Empty(PipeBendFolder.Fold(new[]{pipe,bend},Graph()).BendsConsumed);
        var opts=new SpecBuilderOptions {IncludePipeBendsAsPipe=true,Topology=Graph()};
        Assert.Equal(1.5,new SpecRowBuilder(opts).Build(new[]{pipe,bend}).Sum(r=>r.Qty));
    }

    [Theory] [InlineData("NaN")] [InlineData("Infinity")]
    public void InvalidBendDoesNotPoisonPipe(string length)
    {
        var bend=Bend(2); bend.Length=length;
        Assert.Empty(PipeBendFolder.Fold(new[]{Pipe(1),bend},Graph()).BendsConsumed);
    }

    [Theory] [InlineData("wall")] [InlineData("pressure")] [InlineData("facing")]
    public void DifferentTechnicalPropertiesDoNotMerge(string difference)
    {
        var a=Pipe(1); var b=Pipe(2);
        if(difference=="wall") b.WallThickness="8";
        if(difference=="pressure") b.PressureClass="PN40";
        if(difference=="facing") b.Facing="RF";
        Assert.Equal(2,new SpecRowBuilder().Build(new[]{a,b}).Count);
    }

    [Fact] public void DrawingIdsPreservePartsAndIsolateTopologyAndExclusions()
    {
        var mapper=new DrawingPartIds(); var a=Pipe(1); var b=Pipe(1);
        var ownedA=new HashSet<int>{1}; var ownedB=new HashSet<int>();
        var graphA=Graph(); var graphB=Graph();
        mapper.Remap("A.dwg",new[]{a},ownedA,graphA);
        mapper.Remap("B.dwg",new[]{b},ownedB,graphB);
        Assert.NotEqual(a.PnPID,b.PnPID); Assert.Equal(1,a.SourcePnPID);
        Assert.Empty(graphA.Keys.Intersect(graphB.Keys));
        Assert.Equal(2,Assert.Single(new SpecRowBuilder().Build(new[]{a,b})).Qty);
        Assert.Equal(1,Assert.Single(new SpecRowBuilder(new(){EquipmentOwnedPnPIds=ownedA}).Build(new[]{a,b})).Qty);
    }

    [Fact] public void FoldedBendContributesItsOwnMass()
    {
        var bend = Bend(2);
        bend.Weight = "10";
        var builder = new SpecRowBuilder(new() { IncludePipeBendsAsPipe = true, Topology = Graph() });
        var row = Assert.Single(builder.Build(new[] { Pipe(1), bend }));
        Assert.Equal(1.5, row.Qty);
        Assert.Equal(13.333, row.Weight);
    }

    [Theory]
    [InlineData("ГОСТ 8734-75", true)]
    [InlineData("ГОСТ 8732-78", false)]
    public void FoldUsesPipeStandardFromBendDescription(string pipeStandard, bool compatible)
    {
        var pipe = Pipe(1);
        pipe.DesignStd = pipeStandard;
        var bend = Bend(2);
        bend.DesignStd = "ГОСТ 8733-74";
        bend.PartSizeLongDesc = "Изгиб трубы, Труба 100х4 ГОСТ 8734-75/В 20 ГОСТ 8733-74";
        var builder = new SpecRowBuilder(new() { IncludePipeBendsAsPipe = true, Topology = Graph() });
        var rows = builder.Build(new[] { pipe, bend });
        Assert.Equal(compatible ? 1 : 2, rows.Count);
        Assert.Equal(compatible ? 1.5 : 1, Assert.Single(rows, row => row.Name == "Pipe DN100").Qty);
    }

    [Fact]
    public void BendUsesTheSameTotalMassInAllOutputModes()
    {
        var bend = Bend(2);
        bend.Weight = "20";
        var pieces = Assert.Single(new SpecRowBuilder().Build(new[] { bend }));
        var orphan = Assert.Single(new SpecRowBuilder(new() { IncludePipeBendsAsPipe = true }).Build(new[] { bend }));
        var folded = Assert.Single(new SpecRowBuilder(new() { IncludePipeBendsAsPipe = true, Topology = Graph() })
            .Build(new[] { Pipe(1), bend }));
        Assert.Equal(20, pieces.Weight);
        Assert.Equal(40, orphan.Weight);
        Assert.Equal(20, folded.Weight);
    }

    [Fact]
    public void PartiallyKnownMassIsBlankInTheDocument()
    {
        var missing = Pipe(2);
        missing.LinearWeight = null;
        var builder = new SpecRowBuilder();
        var row = Assert.Single(builder.Build(new[] { Pipe(1), missing }));
        Assert.Equal(2, row.Qty);
        Assert.Equal("", SpecTemplateWriter.SpecRowCells(1, row)[7]);
        Assert.Contains(builder.ReviewItems, item => item.PnPID == 2);
    }

    [Theory]
    [InlineData("Existing", "L1", true)]
    [InlineData("New", "L2", true)]
    [InlineData("New", "L1", false)]
    public void CompanionExclusionOnlyAppliesToValvesOfSelectedStatusAndLine(
        string valveStatus, string valveLine, bool keepFlange)
    {
        var valve = new PartRecord { PnPID = 1, PartCategory = "Valves", Status = valveStatus, LineNumberTag = valveLine };
        var joint = new PartRecord { PnPID = 2, PnPClassName = "P3dConnector", Status = "New" };
        var flange = new PartRecord { PnPID = 3, PartCategory = "Flanges", Status = "New", LineNumberTag = "L1", Weight = "1" };
        var graph = new Dictionary<int, List<int>> { [1] = new() { 2 }, [2] = new() { 1, 3 } };
        var builder = new SpecRowBuilder(new()
        {
            ExcludeValveCompanions = true, ExcludeValvesAndInstruments = true,
            Statuses = new[] { "New" }, Lines = new[] { "L1" }, Topology = graph,
        });
        Assert.Equal(keepFlange, builder.Build(new[] { valve, joint, flange }).Any(row => row.Category == "Flanges"));
    }

    [Fact] public void FoldedBendWithoutMassRequestsReview()
    {
        var bend = Bend(2);
        bend.LinearWeight = null;
        var builder = new SpecRowBuilder(new() { IncludePipeBendsAsPipe = true, Topology = Graph() });
        var row = Assert.Single(builder.Build(new[] { Pipe(1), bend }));
        Assert.Equal(1.5, row.Qty);
        Assert.Contains(builder.ReviewItems, item => item.PnPID == 2 && item.Reason.Contains("Масса"));
    }

    [Fact] public void InvalidTargetDoesNotMoveBendMetresToDifferentDiameter()
    {
        var target = Pipe(1);
        target.LengthUnit = "furlong";
        var bend = Bend(2);
        var other = Pipe(3);
        target.NominalDiameter = bend.NominalDiameter = other.NominalDiameter = "4";
        target.NominalUnit = bend.NominalUnit = "in";
        other.NominalUnit = "mm";
        var builder = new SpecRowBuilder(new() { IncludePipeBendsAsPipe = true, Topology = Graph() });
        var rows = builder.Build(new[] { target, bend, other });
        Assert.Equal(1, Assert.Single(rows, row => row.NominalDiameterMm == 4).Qty);
        Assert.Equal(0.5, Assert.Single(rows, row => row.Name == bend.PartSizeLongDesc).Qty);
    }

    [Fact] public void BendChoosesAUsableNeighbourWhenBothAreConnected()
    {
        var invalid = Pipe(1);
        invalid.LengthUnit = "furlong";
        var valid = Pipe(3);
        var bend = Bend(2);
        var graph = new Dictionary<int, List<int>> { [2] = new() { 1, 3 } };
        var builder = new SpecRowBuilder(new() { IncludePipeBendsAsPipe = true, Topology = graph });
        var row = Assert.Single(builder.Build(new[] { invalid, bend, valid }));
        Assert.Equal(1.5, row.Qty);
        Assert.Equal(valid.PartSizeLongDesc, row.Name);
        Assert.Contains(builder.ReviewItems, item => item.PnPID == 1);
    }

    [Theory] [InlineData("drawing")] [InlineData("line")] [InlineData("far")] [InlineData("near")]
    public void CompanionSearchDoesNotDeleteUnrelatedGasket(string difference)
    {
        var valve=new PartRecord{PnPID=1,PartCategory="Valves"};
        var connector=new PartRecord{PnPID=2,PnPClassName="P3dConnector"};
        var flange=new PartRecord{PnPID=3,PartCategory="Flanges",NominalDiameter="100",PositionX="0",PositionY="0",PositionZ="0"};
        var gasket=new PartRecord{PnPID=4,PartCategory="Fasteners",ShortDescription="gasket",NominalDiameter="100",PositionX="0",PositionY="0",PositionZ="0"};
        if(difference=="drawing") gasket.SourceDwgPath="B.dwg";
        if(difference=="line") gasket.LineNumberTag="L2";
        if(difference=="far") gasket.PositionX="10000";
        var graph=new Dictionary<int,List<int>>{[1]=new(){2},[2]=new(){1,3}};
        Assert.DoesNotContain(4,ValveCompanionFinder.Discover(new[]{valve,connector,flange,gasket},graph));
    }
}
