using FluentAssertions;
using Jiten.Core;
using Jiten.Core.Data.JMDict;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Jiten.Tests;

[Collection("JmDictHelper")]
public class JmDictImportDuplicateFormTests
{
    private const string Fixture = """
        <!DOCTYPE JMdict [
        <!ELEMENT JMdict (entry*)>
        <!ELEMENT entry (ent_seq, r_ele+, sense+)>
        <!ELEMENT ent_seq (#PCDATA)>
        <!ELEMENT r_ele (reb, re_inf*)>
        <!ELEMENT reb (#PCDATA)>
        <!ELEMENT re_inf (#PCDATA)>
        <!ENTITY sk "search-only kana form">
        <!ELEMENT sense (gloss+)>
        <!ELEMENT gloss (#PCDATA)>
        <!ATTLIST gloss xml:lang CDATA "eng">
        ]>
        <JMdict>
        <entry>
          <ent_seq>2857539</ent_seq>
          <r_ele><reb>ではでは</reb></r_ele>
          <r_ele><reb>でわでわ</reb></r_ele>
          <r_ele><reb>でゎでゎ</reb><re_inf>&sk;</re_inf></r_ele>
          <sense><gloss>see you</gloss></sense>
        </entry>
        <entry>
          <ent_seq>1000001</ent_seq>
          <r_ele><reb>ねこ</reb></r_ele>
          <r_ele><reb>ネコ</reb></r_ele>
          <sense><gloss>cat</gloss></sense>
        </entry>
        </JMdict>
        """;

    private sealed class Factory(SqliteConnection connection) : IDbContextFactory<JitenDbContext>
    {
        public JitenDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<JitenDbContext>().UseSqlite(connection).Options);
    }

    [Fact]
    public async Task Import_DeduplicatesNormalizedKanaAndPreservesReadingOrder()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var context = factory.CreateDbContext();
        await context.Database.EnsureCreatedAsync();

        var xmlPath = Path.GetTempFileName();
        var furiganaPath = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(xmlPath, Fixture);
            await File.WriteAllTextAsync(furiganaPath, "[]");
            var imported = await JmDictHelper.Import(factory, xmlPath, xmlPath, furiganaPath);
            imported.Should().BeTrue();

            var forms = await context.WordForms.Where(f => f.WordId == 2857539)
                .OrderBy(f => f.ReadingIndex).ToListAsync();
            forms.Should().OnlyContain(f => f.FormType == JmDictFormType.KanaForm);
            forms.Select(f => f.Text).Should().Equal("ではでは", "でわでわ");
            forms.Select(f => f.ReadingIndex).Should().Equal((short)0, (short)1);

            var distinct = await context.WordForms.Where(f => f.WordId == 1000001)
                .OrderBy(f => f.ReadingIndex).Select(f => f.Text).ToListAsync();
            distinct.Should().Equal("ねこ", "ネコ");
        }
        finally
        {
            File.Delete(xmlPath);
            File.Delete(furiganaPath);
        }
    }

    [Fact]
    public async Task ParseSyncEntries_KeepsFirstOfDuplicateNormalizedKana()
    {
        var xmlPath = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(xmlPath, Fixture);
            var result = await JmDictHelper.ParseSyncEntries(xmlPath, xmlPath);

            var forms = result.Entries.Single(e => e.WordId == 2857539).KanaForms;
            forms.Select(f => f.Text).Should().Equal("ではでは", "でわでわ");
            forms.Should().OnlyContain(f => f.InfoTags.Count == 0);

            result.Entries.Single(e => e.WordId == 1000001).KanaForms
                  .Select(f => f.Text).Should().Equal("ねこ", "ネコ");
        }
        finally
        {
            File.Delete(xmlPath);
        }
    }
}
