using FluentAssertions;
using Jiten.Core;
using Jiten.Core.Data.JMDict;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Jiten.Tests;

public class JmDictNameImportChunkedSaveTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly SaveCounter _counter = new();
    private readonly Factory _factory;

    public JmDictNameImportChunkedSaveTests()
    {
        _connection.Open();
        _factory = new Factory(_connection, _counter);
        using var context = _factory.CreateDbContext();
        context.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    private sealed class Factory(SqliteConnection connection, SaveCounter counter) : IDbContextFactory<JitenDbContext>
    {
        public JitenDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<JitenDbContext>().UseSqlite(connection).AddInterceptors(counter).Options);
    }

    private sealed class SaveCounter : SaveChangesInterceptor
    {
        public int Calls { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Calls++;
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task Import_saves_all_names_across_multiple_chunks()
    {
        await ImportAndCheckNames(20_001);
        _counter.Calls.Should().BeGreaterThan(1);
    }

    [Fact]
    public async Task Small_import_saves_all_names_in_one_chunk()
    {
        await ImportAndCheckNames(3);
        _counter.Calls.Should().Be(1);
    }

    private async Task ImportAndCheckNames(int count)
    {
        var path = Path.GetTempFileName();
        try
        {
            WriteNames(path, count);
            var imported = await JmDictHelper.ImportJMNedict(_factory, path);

            imported.Should().BeTrue();
            await using var context = _factory.CreateDbContext();
            (await context.JMDictWords.CountAsync()).Should().Be(count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void WriteNames(string path, int count)
    {
        using var writer = new StreamWriter(path);
        writer.WriteLine("""
            <?xml version="1.0"?>
            <!DOCTYPE JMnedict [
            <!ELEMENT JMnedict (entry*)>
            <!ELEMENT entry (ent_seq, k_ele*, r_ele+, trans*)>
            <!ELEMENT ent_seq (#PCDATA)>
            <!ELEMENT k_ele (keb)>
            <!ELEMENT keb (#PCDATA)>
            <!ELEMENT r_ele (reb)>
            <!ELEMENT reb (#PCDATA)>
            <!ELEMENT trans (name_type*, trans_det*)>
            <!ATTLIST trans xml:lang CDATA #IMPLIED>
            <!ELEMENT name_type (#PCDATA)>
            <!ELEMENT trans_det (#PCDATA)>
            ]>
            <JMnedict>
            """);
        for (var i = 1; i <= count; i++)
        {
            writer.WriteLine($"""
                <entry>
                  <ent_seq>{5_000_000 + i}</ent_seq>
                  <k_ele><keb>名前{i}</keb></k_ele>
                  <r_ele><reb>なまえ{i}</reb></r_ele>
                  <trans><trans_det>Name {i}</trans_det></trans>
                </entry>
                """);
        }
        writer.WriteLine("</JMnedict>");
    }
}
