using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ThixBill.Core.Files;
using ThixBill.Core.Models;

namespace ThixBill.Tests;

/// <summary>
/// MatBill's app API in memory (docs/MATBILL-API.md), as the real one answers: key and right, PUT with the exact revision (409 conflict with current), the
/// change feed with deletions, numbers and PDFs given by the server, no part payments, a DELETE answering 204. Enough for ThixBill's MatBill library.
/// </summary>
internal sealed class FakeMatBill : HttpMessageHandler
{
    public const string Key = "mbk_test";
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, (string Kind, JsonObject Record)> _records = [];
    private readonly List<(long Revision, string Kind, Guid Id)> _deleted = [];
    private long _revision = 1000;
    private int _invoiceCounter;
    private int _quoteCounter;

    public bool CanUseApp { get; set; } = true;

    /// <summary>False: an old MatBill without the sign-in in the browser (device/start answers 401 like any call without a key).</summary>
    public bool SupportsSignIn { get; set; } = true;

    /// <summary>The body of the last <c>device/start</c> (client and device name).</summary>
    public JsonObject? LastSignIn { get; private set; }

    /// <summary>The sign-in waiting for the person: <c>pending</c>, <c>approved</c>, <c>denied</c>, <c>done</c>.</summary>
    public string? SignInState { get; private set; }

    /// <summary>The person allows the computer in the browser.</summary>
    public void Approve() => SignInState = "approved";

    /// <summary>The person says no.</summary>
    public void Deny() => SignInState = "denied";

    public List<string> Calls { get; } = [];

    public Dictionary<string, byte[]> Receipts { get; } = [];

    public JsonObject? Find(Guid id)
    {
        lock (_gate)
        {
            return _records.TryGetValue(id, out var record) ? record.Record : null;
        }
    }

    /// <summary>Another client of MatBill changes a record (the change feed brings it).</summary>
    public void ChangeOnServer(Guid id, Action<JsonObject> change)
    {
        lock (_gate)
        {
            var record = _records[id].Record;
            change(record);
            record["revision"] = ++_revision;
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var prefix = "/api/app/v1/";
        Calls.Add($"{request.Method} {path}");
        if (path.StartsWith(prefix + "device/", StringComparison.Ordinal) && SupportsSignIn)
        {
            var input = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
            return path[(prefix.Length + "device/".Length)..] switch
            {
                "start" => StartSignIn(input),
                "poll" => PollSignIn(input),
                _ => Error(HttpStatusCode.NotFound, "not_found", "Not found."),
            };
        }

        if (request.Headers.Authorization?.Parameter != Key)
        {
            return Error(HttpStatusCode.Unauthorized, "unauthorized", "Unknown key.");
        }

        if (!CanUseApp)
        {
            return Error(HttpStatusCode.Forbidden, "app_not_allowed", "The key may not use the app API.");
        }

        var parts = path[prefix.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        var body = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        lock (_gate)
        {
            return Handle(request.Method, parts, request.RequestUri.Query, body, request.Content?.Headers.ContentType?.MediaType);
        }
    }

    private HttpResponseMessage StartSignIn(JsonObject input)
    {
        LastSignIn = input;
        SignInState = "pending";
        return Json(new JsonObject
        {
            ["deviceCode"] = "geheimer-geraetecode", ["userCode"] = "WXYZ-1234", ["verificationUrl"] = "https://bill.example.com/Admin/Api/Link?code=WXYZ-1234",
            ["interval"] = 1, ["expiresIn"] = 600,
        });
    }

    private HttpResponseMessage PollSignIn(JsonObject input)
    {
        if (input["deviceCode"]?.GetValue<string>() != "geheimer-geraetecode")
        {
            return Error(HttpStatusCode.BadRequest, "expired_token", "Unknown or expired.");
        }

        switch (SignInState)
        {
            case "pending":
                return Error((HttpStatusCode)428, "authorization_pending", "Not allowed yet.");
            case "approved":
                SignInState = "done";
                return Json(new JsonObject { ["token"] = Key, ["accountName"] = "Anna Admin" });
            case "denied":
                return Error(HttpStatusCode.BadRequest, "access_denied", "Denied.");
            default:
                return Error(HttpStatusCode.BadRequest, "expired_token", "Fetched already.");
        }
    }

    private HttpResponseMessage Handle(HttpMethod method, string[] parts, string query, byte[]? body, string? contentType)
    {
        switch (parts)
        {
            case ["info"]:
                return Json(new JsonObject { ["server"] = "MatBill", ["version"] = "0.1.99", ["client"] = "ThixBill", ["smallBusiness"] = false });
            case ["company"]:
                return Json(JsonSerializer.SerializeToNode(new Company { Name = "MatBill GmbH", Street = "Serverweg 1", PostalCode = "10115", City = "Berlin", TaxNumber = "1/2/3", Revision = 7 }, LibraryFiles.Options)!);
            case ["company", "logo"]:
                return Error(HttpStatusCode.NotFound, "not_found", "No logo.");
            case ["changes"]:
                return Changes(query);
            case [var kind, var id] when method == HttpMethod.Put:
                return Put(kind, Guid.Parse(id), JsonNode.Parse(body!)!.AsObject());
            case [var kind, var id] when method == HttpMethod.Delete:
                return Delete(kind, Guid.Parse(id));
            case ["documents", var id, "issue"]:
                return Issue(Guid.Parse(id));
            case ["documents", var id, "cancel"]:
                return Cancel(Guid.Parse(id));
            case ["documents", var id, "payments"] when method == HttpMethod.Post:
                return Pay(Guid.Parse(id), JsonNode.Parse(body!)!.AsObject());
            case ["documents", var id, "payments", _] when method == HttpMethod.Delete:
                var invoice = _records[Guid.Parse(id)].Record;
                invoice["payments"] = new JsonArray();
                invoice["status"] = "Open";
                invoice["paidDate"] = null;
                Touch(invoice);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            case ["documents", var id, "status"]:
                var quote = _records[Guid.Parse(id)].Record;
                quote["status"] = JsonNode.Parse(body!)!["status"]!.GetValue<string>();
                Touch(quote);
                return Json(quote);
            case ["documents", var id, "sent"]:
                var sent = _records[Guid.Parse(id)].Record;
                sent["sentAt"] = DateTimeOffset.UtcNow.ToString("O");
                Touch(sent);
                return Json(sent);
            case ["documents", var id, "pdf"]:
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("%PDF-1.7 MatBill"u8.ToArray()) };
            case ["expenses", var id, "receipts"] when method == HttpMethod.Post:
                var expense = _records[Guid.Parse(id)].Record;
                Receipts["beleg.pdf"] = FilePart(body!);
                expense["receipts"] = new JsonArray("beleg.pdf");
                Touch(expense);
                return Json(expense);
            case ["expenses", _, "receipts", var name]:
                return Receipts.TryGetValue(Uri.UnescapeDataString(name), out var file)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file) }
                    : Error(HttpStatusCode.NotFound, "not_found", "No such receipt.");
            default:
                return Error(HttpStatusCode.NotFound, "not_found", "Not found.");
        }
    }

    private HttpResponseMessage Changes(string query)
    {
        var since = query.StartsWith("?since=", StringComparison.Ordinal) ? long.Parse(query[7..]) : 0;
        var changes = new JsonObject { ["cursor"] = _revision.ToString(), ["full"] = since == 0, ["hasMore"] = false };
        foreach (var name in new[] { "customers", "products", "documents", "recurring", "expenses" })
        {
            changes[name] = new JsonArray([.. _records.Values.Where(record => record.Kind == name && record.Record["revision"]!.GetValue<long>() > since).Select(record => (JsonNode?)record.Record.DeepClone())]);
        }

        changes["deleted"] = new JsonArray([.. _deleted.Where(entry => entry.Revision > since).Select(entry => (JsonNode?)new JsonObject { ["kind"] = KindName(entry.Kind), ["id"] = entry.Id.ToString("D") })]);
        return Json(changes);
    }

    private HttpResponseMessage Put(string kind, Guid id, JsonObject record)
    {
        var sent = record["revision"]?.GetValue<long>() ?? 0;
        if (_records.TryGetValue(id, out var existing))
        {
            if (existing.Record["revision"]!.GetValue<long>() != sent)
            {
                return Conflict(existing.Record);
            }

            if (kind == "documents" && existing.Record["status"]!.GetValue<string>() != "Draft")
            {
                return Error(HttpStatusCode.Conflict, "not_draft", "Only drafts change.");
            }
        }
        else if (sent != 0)
        {
            return Error(HttpStatusCode.Conflict, "deleted", "The record was deleted.");
        }

        record["id"] = id.ToString("D");
        record["updatedBy"] = "MatBill";
        if (kind == "customers" && string.IsNullOrEmpty(record["number"]?.GetValue<string>()))
        {
            record["number"] = $"K-{_records.Values.Count(entry => entry.Kind == "customers") + 1:0000}";
        }

        Touch(record);
        _records[id] = (kind, record);
        return Json(record);
    }

    private HttpResponseMessage Delete(string kind, Guid id)
    {
        if (!_records.Remove(id))
        {
            return Error(HttpStatusCode.NotFound, "not_found", "Not found.");
        }

        _deleted.Add((++_revision, kind, id));
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage Issue(Guid id)
    {
        var document = _records[id].Record;
        var quote = document["type"]!.GetValue<string>() == "Quote";
        document["number"] = quote ? $"AN-2026-{++_quoteCounter:0000}" : $"MB-2026-{++_invoiceCounter:0000}";
        document["status"] = "Open";
        Touch(document);
        return Json(document);
    }

    private HttpResponseMessage Cancel(Guid id)
    {
        var invoice = _records[id].Record;
        var cancellationId = Guid.NewGuid();
        var cancellation = invoice.DeepClone().AsObject();
        cancellation["id"] = cancellationId.ToString("D");
        cancellation["type"] = "Cancellation";
        cancellation["status"] = "Paid";
        cancellation["number"] = $"MB-2026-{++_invoiceCounter:0000}";
        cancellation["cancelsId"] = id.ToString("D");
        cancellation["grossTotal"] = -invoice["grossTotal"]!.GetValue<decimal>();
        Touch(cancellation);
        _records[cancellationId] = ("documents", cancellation);
        invoice["status"] = "Cancelled";
        invoice["cancellationId"] = cancellationId.ToString("D");
        Touch(invoice);
        return Json(new JsonObject { ["cancelled"] = invoice.DeepClone(), ["cancellation"] = cancellation.DeepClone() });
    }

    private HttpResponseMessage Pay(Guid id, JsonObject payment)
    {
        var invoice = _records[id].Record;
        if (payment["amount"]!.GetValue<decimal>() < invoice["grossTotal"]!.GetValue<decimal>())
        {
            return Error((HttpStatusCode)422, "partial_not_supported", "Part payments are not supported.");
        }

        payment["id"] = Guid.NewGuid().ToString("D");
        invoice["payments"] = new JsonArray(payment);
        invoice["status"] = "Paid";
        invoice["paidDate"] = payment["date"]!.DeepClone();
        Touch(invoice);
        return Json(invoice);
    }

    /// <summary>The file of a multipart body (one part: headers, an empty line, the bytes, the closing boundary).</summary>
    private static byte[] FilePart(byte[] body)
    {
        var text = Encoding.UTF8.GetString(body);
        var start = text.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
        var end = text.LastIndexOf("\r\n--", StringComparison.Ordinal);
        return Encoding.UTF8.GetBytes(text[start..end]);
    }

    private void Touch(JsonObject record) => record["revision"] = ++_revision;

    private static string KindName(string kind) => kind switch
    {
        "customers" => "Customer",
        "products" => "Product",
        "documents" => "Document",
        "recurring" => "Recurring",
        _ => "Expense",
    };

    private static HttpResponseMessage Conflict(JsonObject current) => new(HttpStatusCode.Conflict)
    {
        Content = new StringContent(new JsonObject { ["error"] = "conflict", ["message"] = "Changed meanwhile.", ["current"] = current.DeepClone() }.ToJsonString(), Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Json(JsonNode node) => new(HttpStatusCode.OK) { Content = new StringContent(node.ToJsonString(), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Error(HttpStatusCode status, string code, string message) => new(status)
    {
        Content = new StringContent(new JsonObject { ["error"] = code, ["message"] = message }.ToJsonString(), Encoding.UTF8, "application/json"),
    };
}
