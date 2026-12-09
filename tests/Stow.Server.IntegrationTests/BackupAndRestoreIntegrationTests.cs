using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

public class BackupAndRestoreIntegrationTests
{
    [Fact]
    public async Task Physical_backup_refuses_without_a_root_and_logical_export_import_work_end_to_end()
    {
        using var local = await StowLocal.StartAsync();
        using var client = new HttpClient { BaseAddress = local.ApiUri };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", local.AdminToken);

        // 1. Create a database 'store' and stow_box 'items' with documents
        var createDbRes = await client.PostAsync("/v2/dbs", new StringContent("{\"name\":\"store\"}", Encoding.UTF8, "application/json"));
        createDbRes.StatusCode.Should().Be(HttpStatusCode.Created);

        var createColRes = await client.PostAsync("/v2/dbs/store/boxes", new StringContent("{\"name\":\"items\"}", Encoding.UTF8, "application/json"));
        createColRes.StatusCode.Should().Be(HttpStatusCode.Created);

        var insertDocRes = await client.PostAsync("/v2/dbs/store/boxes/items/documents", new StringContent("{\"name\":\"Widget A\",\"price\":29.99}", Encoding.UTF8, "application/json"));
        insertDocRes.StatusCode.Should().Be(HttpStatusCode.Created);

        // 2. Physical backup needs a backup root (spec 005 R1.2): with none it refuses by name, and names the setting.
        var backupRes = await client.PostAsync("/v2/_backups", null);
        backupRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var backupJson = await backupRes.Content.ReadAsStringAsync();
        backupJson.Should().Contain("backup_not_configured").And.Contain("backup.root");

        // 3. Test Logical Export GET /v2/dbs/store/_export (D2)
        var exportRes = await client.GetAsync("/v2/dbs/store/_export");
        exportRes.StatusCode.Should().Be(HttpStatusCode.OK);
        exportRes.Content.Headers.ContentType?.MediaType.Should().Be("application/vnd.stow.archive+zip");
        var archiveBytes = await exportRes.Content.ReadAsByteArrayAsync();
        archiveBytes.Should().NotBeEmpty();

        // 4. Test Conflict on Import without overwrite POST /v2/dbs/store/_import (D3, C3)
        var conflictImportContent = new ByteArrayContent(archiveBytes);
        conflictImportContent.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.stow.archive+zip");
        var conflictRes = await client.PostAsync("/v2/dbs/store/_import", conflictImportContent);
        conflictRes.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // 5. Test Successful Overwrite Import POST /v2/dbs/store/_import?overwrite=true (D3)
        var overwriteContent = new ByteArrayContent(archiveBytes);
        overwriteContent.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.stow.archive+zip");
        var overwriteRes = await client.PostAsync("/v2/dbs/store/_import?overwrite=true", overwriteContent);
        overwriteRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var overwriteJson = await overwriteRes.Content.ReadAsStringAsync();
        overwriteJson.Should().Contain("restored");

        // Drop 'store' so stow_box 'items' is released before restoring to new database name
        var dropRes = await client.DeleteAsync("/v2/dbs/store");
        dropRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // 6. Test Import into new Database POST /v2/dbs/store_restored/_import (D3, C4)
        var newDbContent = new ByteArrayContent(archiveBytes);
        newDbContent.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.stow.archive+zip");
        var newDbRes = await client.PostAsync("/v2/dbs/store_restored/_import", newDbContent);
        var errStr = await newDbRes.Content.ReadAsStringAsync();
        newDbRes.StatusCode.Should().Be(HttpStatusCode.OK, $"Error body: {errStr}");

        // 7. Verify documents in restored database
        var docsRes = await client.GetAsync("/v2/dbs/store_restored/boxes/items/documents");
        docsRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var docsJson = await docsRes.Content.ReadAsStringAsync();
        docsJson.Should().Contain("Widget A");

        // 8. Test Corrupted Archive Rejection POST /v2/dbs/corrupt_db/_import (F1)
        var corruptContent = new ByteArrayContent(new byte[] { 0x00, 0x01, 0x02, 0x03 });
        corruptContent.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.stow.archive+zip");
        var corruptRes = await client.PostAsync("/v2/dbs/corrupt_db/_import", corruptContent);
        corruptRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
