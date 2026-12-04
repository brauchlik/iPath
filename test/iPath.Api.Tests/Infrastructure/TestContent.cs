using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using ImageMagick;
using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Infrastructure;

// Groups, cases, images and comments as a test needs them: written straight through the domain and the host's own
// AppDbContext and blob store, so a test sets up exactly the scope it checks.
public static class TestContent
{
    public static async Task<Group> CreateGroupAsync(this ApiFactory factory, Guid communityId, GroupMembershipMode mode, CancellationToken ct)
    {
        var group = Group.Create(Guid.CreateVersion7(), communityId, $"Group {Guid.NewGuid():N}", mode, null, factory.Time.GetUtcNow()).Value;
        await factory.SaveAsync(db => db.Groups.Add(group), ct);
        return group;
    }

    public static Task AddGroupMemberAsync(this ApiFactory factory, Guid groupId, Guid userId, CancellationToken ct) =>
        factory.SaveAsync(
            db =>
            {
                if (!db.GroupMembers.Any(m => m.GroupId == groupId && m.UserId == userId))
                {
                    db.GroupMembers.Add(GroupMember.Add(Guid.CreateVersion7(), groupId, userId, factory.Time.GetUtcNow()));
                }
            },
            ct);

    public static Task AssignModeratorAsync(this ApiFactory factory, Guid groupId, Guid userId, CancellationToken ct) =>
        factory.SaveAsync(
            db =>
            {
                var row = db.GroupMembers.SingleOrDefault(m => m.GroupId == groupId && m.UserId == userId);
                var now = factory.Time.GetUtcNow();
                if (row is null)
                {
                    db.GroupMembers.Add(GroupMember.Create(Guid.CreateVersion7(), groupId, userId, GroupRole.Moderator, false, null, now).Value);
                }
                else
                {
                    row.Change(GroupRole.Moderator, row.Consultant, null, now);
                }
            },
            ct);

    // The Save of one group row as the grid sends it (PUT /api/groups/{id}/member-rows): the state the client loaded is the row as it is now.
    public static async Task<HttpResponseMessage> SaveGroupRowAsync(
        this ApiFactory factory,
        HttpClient client,
        Guid groupId,
        Guid userId,
        string? role,
        CancellationToken ct,
        string? banReason = null)
    {
        var row = await factory.WithDbContextAsync(db => db.GroupMembers.AsNoTracking().SingleOrDefaultAsync(m => m.GroupId == groupId && m.UserId == userId, ct));
        var item = new { userId, role, consultant = row?.Consultant ?? false, banReason, expectedRole = row?.Role.ToString(), expectedConsultant = row?.Consultant ?? false };
        return await client.SendJsonAsync(HttpMethod.Put, $"/api/groups/{groupId}/member-rows", new { items = new[] { item } }, ct);
    }

    public static Task BanGroupMemberAsync(this ApiFactory factory, Guid groupId, Guid userId, string reason, CancellationToken ct) =>
        factory.SaveAsync(
            db =>
            {
                var row = db.GroupMembers.SingleOrDefault(m => m.GroupId == groupId && m.UserId == userId);
                var now = factory.Time.GetUtcNow();
                if (row is null)
                {
                    db.GroupMembers.Add(GroupMember.Create(Guid.CreateVersion7(), groupId, userId, GroupRole.Banned, false, reason, now).Value);
                }
                else
                {
                    row.Change(GroupRole.Banned, false, reason, now);
                }
            },
            ct);

    public static async Task<Case> CreateCaseAsync(
        this ApiFactory factory,
        Guid groupId,
        Guid ownerId,
        CaseState state,
        CancellationToken ct,
        string? description = null,
        DescriptionFormat format = DescriptionFormat.Plain,
        DateTimeOffset? enteredOn = null,
        string? title = null,
        string? subtitle = null)
    {
        var now = factory.Time.GetUtcNow();
        var values = new CaseValues(title ?? $"Case {Guid.NewGuid():N}", "T-1", description, format, "Histology", "C44.6", subtitle);
        var created = Case.Create(Guid.CreateVersion7(), groupId, ownerId, values, enteredOn ?? now, null, now).Value;
        switch (state)
        {
            case CaseState.Published:
                created.Publish(now);
                break;
            case CaseState.Unpublished:
                created.Publish(now);
                created.Unpublish(now);
                break;
            case CaseState.Removed:
                created.Remove("Test removal", now);
                break;
        }

        await factory.SaveAsync(db => db.Cases.Add(created), ct);
        return created;
    }

    // Content null: the row only, no blob (the original is missing).
    public static async Task<CaseImage> AddImageAsync(
        this ApiFactory factory,
        Guid caseId,
        int sortOrder,
        string fileName,
        string contentType,
        byte[]? content,
        CancellationToken ct,
        CaseDocument? parent = null)
    {
        var document = CaseDocument.Image(Guid.CreateVersion7(), caseId, parent, sortOrder, null).Value;
        var id = document.Id;
        var key = CaseImage.BlobKeyFor(caseId, id);
        var storage = factory.Services.GetRequiredService<IBlobStorage>();
        if (content is not null)
        {
            await storage.WriteAsync(key, new MemoryStream(content), ct);
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(content ?? []));
        var image = CaseImage.Create(id, caseId, fileName, contentType, content?.Length ?? 0, storage.DefaultProfileId, key, hash).Value;
        await factory.SaveAsync(
            db =>
            {
                db.CaseDocuments.Add(document);
                db.CaseImages.Add(image);
            },
            ct);
        return image;
    }

    // A Wsi row written straight with a stored zip, as one from before the stricter directory check could exist: no upload check ran.
    public static async Task<CaseImage> AddSlideAsync(this ApiFactory factory, Guid caseId, byte[] zip, CancellationToken ct)
    {
        var document = CaseDocument.StoredFile(CaseDocumentKind.Wsi, Guid.CreateVersion7(), caseId, null, 0, null).Value;
        var key = CaseImage.BlobKeyFor(caseId, document.Id);
        var storage = factory.Services.GetRequiredService<IBlobStorage>();
        await storage.WriteAsync(key, new MemoryStream(zip), ct);
        var file = CaseImage.CreateFile(document.Id, caseId, "slide.dzi.zip", "application/zip", zip.Length, storage.DefaultProfileId, key, Convert.ToHexStringLower(SHA256.HashData(zip))).Value;
        await factory.SaveAsync(
            db =>
            {
                db.CaseDocuments.Add(document);
                db.CaseImages.Add(file);
            },
            ct);
        return file;
    }

    // A plain attachment (kind File), written straight with a stored blob.
    public static async Task<CaseImage> AddPlainFileAsync(this ApiFactory factory, Guid caseId, byte[] content, CancellationToken ct, string fileName = "attachment.bin", string contentType = "application/octet-stream")
    {
        var document = CaseDocument.StoredFile(CaseDocumentKind.File, Guid.CreateVersion7(), caseId, null, 0, null).Value;
        var key = CaseImage.BlobKeyFor(caseId, document.Id);
        var storage = factory.Services.GetRequiredService<IBlobStorage>();
        await storage.WriteAsync(key, new MemoryStream(content), ct);
        var file = CaseImage.CreateFile(document.Id, caseId, fileName, contentType, content.Length, storage.DefaultProfileId, key, Convert.ToHexStringLower(SHA256.HashData(content))).Value;
        await factory.SaveAsync(
            db =>
            {
                db.CaseDocuments.Add(document);
                db.CaseImages.Add(file);
            },
            ct);
        return file;
    }

    public static async Task<CaseDocument> AddFolderAsync(
        this ApiFactory factory,
        Guid caseId,
        int sortOrder,
        string title,
        CancellationToken ct,
        CaseDocument? parent = null)
    {
        var folder = CaseDocument.Folder(Guid.CreateVersion7(), caseId, parent, sortOrder, title, $"About {title}", null).Value;
        await factory.SaveAsync(db => db.CaseDocuments.Add(folder), ct);
        return folder;
    }

    // Grace: none by default, so the comment is locked at once (an old opinion); D1 tests pass one to get an unlocked one.
    public static async Task<Comment> AddCommentAsync(
        this ApiFactory factory,
        Guid caseId,
        Guid authorId,
        string text,
        DateTimeOffset postedOn,
        CancellationToken ct,
        TimeSpan? grace = null)
    {
        var comment = Comment.Post(Guid.CreateVersion7(), caseId, null, authorId, text, postedOn, grace ?? TimeSpan.Zero).Value;
        await factory.SaveAsync(db => db.Comments.Add(comment), ct);
        return comment;
    }

    // The stable "code" of a ProblemDetails answer, or null.
    public static async Task<string?> ProblemCodeAsync(this HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrEmpty(text) || response.Content.Headers.ContentType?.MediaType != "application/problem+json")
        {
            return null;
        }

        using var json = System.Text.Json.JsonDocument.Parse(text);
        return json.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    public static byte[] ImageBytes(MagickFormat format, uint width = 640, uint height = 480)
    {
        using var image = new MagickImage(new MagickColor("#3b5f8e"), width, height);
        return image.ToByteArray(format);
    }

    // A valid greyscale PNG of the given size whose rows are all zero: a few hundred KB that decode to width × height pixels.
    public static byte[] ZeroPng(uint width, uint height)
    {
        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        var rows = new MemoryStream();
        using (var deflate = new ZLibStream(rows, CompressionLevel.Optimal, leaveOpen: true))
        {
            var row = new byte[width + 1];
            for (var y = 0; y < height; y++)
            {
                deflate.Write(row);
            }
        }

        var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        WriteChunk(png, "IHDR", header);
        WriteChunk(png, "IDAT", rows.ToArray());
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void WriteChunk(Stream png, string type, byte[] data)
    {
        var typeAndData = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        var number = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(number, (uint)data.Length);
        png.Write(number);
        png.Write(typeAndData);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc32(typeAndData));
        png.Write(number);
    }

    private static uint Crc32(byte[] bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
        }

        return ~crc;
    }

    public static (uint Width, uint Height, MagickFormat Format) Describe(byte[] content)
    {
        var info = new MagickImageInfo(content);
        return (info.Width, info.Height, info.Format);
    }
}
