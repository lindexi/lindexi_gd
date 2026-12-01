using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FourierContour.Tests;

[TestClass]
public sealed class ContourModelFileTests
{
    private const int HeaderSize = 9 * sizeof(int);
    private readonly string _directory = Directory.CreateTempSubdirectory("FourierNet.ModelFile-").FullName;

    [TestCleanup]
    public void RemoveModelFiles() => Directory.Delete(_directory, recursive: true);

    [STATestMethod]
    public void V4RoundTripPreservesLongSideAndAll24Harmonics()
    {
        string path = TrainAndSaveModel();
        var model = ContourModel.Load(path);
        string imagePath = Path.Combine(AppContext.BaseDirectory, "Assets", "1.png");
        float[] expected = model.Predict(ContourData.ReadNetworkImage(imagePath, 64));
        string roundTripPath = Path.Combine(_directory, "round-trip.bin");
        model.Save(roundTripPath);

        var reloaded = ContourModel.Load(roundTripPath);
        Assert.AreEqual(64, reloaded.MaxInputSide);
        Assert.AreEqual(98, expected.Length);
        CollectionAssert.AreEqual(expected, reloaded.PredictImage(imagePath));
        CollectionAssert.AreEqual(File.ReadAllBytes(path), File.ReadAllBytes(roundTripPath));
        using var reader = new BinaryReader(File.OpenRead(roundTripPath));
        Assert.AreEqual(0x544E4346, reader.ReadInt32());
        Assert.AreEqual(4, reader.ReadInt32());
    }

    [STATestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(99)]
    public void LoadRejectsUnsupportedVersionEvenWithCurrentPayload(int version)
    {
        string path = TrainAndSaveModel();
        OverwriteHeaderField(path, 1, version);

        Assert.ThrowsException<InvalidDataException>(() => ContourModel.Load(path));
    }

    [STATestMethod]
    [DataRow(0, 0)]
    [DataRow(2, 31)]
    [DataRow(2, 1025)]
    [DataRow(3, 255)]
    [DataRow(4, 47)]
    [DataRow(5, 0)]
    [DataRow(5, int.MaxValue)]
    [DataRow(5, 34)]
    [DataRow(5, 38)]
    [DataRow(6, 0)]
    [DataRow(7, 0)]
    [DataRow(8, 0)]
    public void LoadRejectsInvalidHeaderOrMismatchedPayload(int field, int value)
    {
        string path = TrainAndSaveModel();
        OverwriteHeaderField(path, field, value);

        Assert.ThrowsException<InvalidDataException>(() => ContourModel.Load(path));
    }

    [STATestMethod]
    [DataRow(0)]
    [DataRow(HeaderSize - 1)]
    [DataRow(HeaderSize)]
    public void LoadRejectsTruncatedFiles(int length)
    {
        string path = TrainAndSaveModel();
        using (var stream = File.OpenWrite(path))
        {
            stream.SetLength(length);
        }

        Assert.ThrowsException<InvalidDataException>(() => ContourModel.Load(path));
    }

    [STATestMethod]
    public void LoadRejectsTrailingData()
    {
        string path = TrainAndSaveModel();
        using (var stream = File.Open(path, FileMode.Append))
        {
            stream.WriteByte(0);
        }

        Assert.ThrowsException<InvalidDataException>(() => ContourModel.Load(path));
    }

    private static void OverwriteHeaderField(string path, int field, int value)
    {
        using var writer = new BinaryWriter(File.OpenWrite(path));
        writer.BaseStream.Position = field * sizeof(int);
        writer.Write(value);
    }

    private string TrainAndSaveModel()
    {
        string path = Path.Combine(_directory, "model.bin");
        ContourTrainer.Train(Path.Combine(AppContext.BaseDirectory, "Assets"), path,
            new TrainingSettings(Epochs: 1, MaxInputSide: 64));
        return path;
    }
}
