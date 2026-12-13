using System.Collections.Concurrent;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddSingleton<WheelCareStore>();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
    options.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title = "WheelCare API",
        Version = "v1"
    }));

var app = builder.Build();
app.UseCors();
app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/api/health", () => Results.Ok(new { status = "ok", service = "WheelCare API", version = "1.0" }));
app.MapGet("/api/branches", (WheelCareStore store) => Results.Ok(store.Branches));

app.MapPost("/api/auth/send-otp", (SendOtpRequest request, WheelCareStore store) =>
{
    if (string.IsNullOrWhiteSpace(request.MobileNumber))
        return Results.BadRequest(new { message = "Mobile number is required." });

    var mobile = NormalizeMobile(request.MobileNumber);
    store.Otps[mobile] = new OtpEntry("123456", DateTimeOffset.UtcNow.AddMinutes(5));
    return Results.Ok(new { message = "OTP sent." });
});

app.MapPost("/api/auth/verify-otp", (VerifyOtpRequest request, WheelCareStore store) =>
{
    var mobile = NormalizeMobile(request.MobileNumber);
    if (!store.Otps.TryGetValue(mobile, out var otp) || otp.ExpiresAt < DateTimeOffset.UtcNow || otp.Value != request.Otp)
        return Results.Unauthorized();

    var branch = store.Branches.FirstOrDefault(x => x.Id == request.BranchId && x.Status == "ACTIVE");
    if (branch is null)
        return Results.BadRequest(new { message = "Select a valid active branch." });

    store.Otps.TryRemove(mobile, out _);
    var user = store.Users.FirstOrDefault(x => x.MobileNumber == mobile);
    user ??= new AppUser(store.NextId(), "Demo User", mobile, "SUPERVISOR", branch.Id);
    return Results.Ok(new { token = $"demo-{user.Id}-{branch.Id}", user, branch });
});

app.MapGet("/api/dashboard", (long branchId, WheelCareStore store) =>
{
    var cards = store.JobCards.Where(x => x.BranchId == branchId).ToList();
    var invoices = store.Invoices.Where(x => x.BranchId == branchId).ToList();
    return Results.Ok(new
    {
        todayJobCards = cards.Count(x => x.ServiceDate.Date == DateTime.UtcNow.Date),
        openJobCards = cards.Count(x => x.Status == "OPEN"),
        todayRevenue = invoices.Where(x => x.CreatedDate.Date == DateTime.UtcNow.Date).Sum(x => x.NetTotal),
        outstanding = invoices.Sum(x => x.BalanceAmount),
        repeatCustomers = cards.GroupBy(x => x.OwnerVehicleId).Count(x => x.Count() > 1)
    });
});

app.MapGet("/api/tyres", (WheelCareStore store) => Results.Ok(store.Tyres));
app.MapPost("/api/tyres", (TyreMaster request, WheelCareStore store) =>
{
    var tyre = request with { Id = store.NextId(), DisplayName = request.DisplayName ?? request.FormatDisplayName() };
    store.Tyres.Add(tyre);
    return Results.Created($"/api/tyres/{tyre.Id}", tyre);
});

app.MapGet("/api/vehicles", (WheelCareStore store) => Results.Ok(store.VehicleMasters));
app.MapGet("/api/owners", (string? search, long branchId, WheelCareStore store) =>
{
    var results = store.Owners.Where(owner =>
        owner.BranchId == branchId &&
        (string.IsNullOrWhiteSpace(search) || owner.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
         owner.PrimaryPhone.Contains(search, StringComparison.OrdinalIgnoreCase) ||
         store.OwnerVehicles.Any(vehicle => vehicle.OwnerId == owner.Id && vehicle.BranchId == branchId &&
             vehicle.RegistrationNumber.Contains(search, StringComparison.OrdinalIgnoreCase))));
    return Results.Ok(results);
});

app.MapPost("/api/owners", (CreateOwnerRequest request, WheelCareStore store) =>
{
    var owner = new Owner(store.NextId(), request.Name, request.PrimaryPhone, request.AlternatePhone,
        request.Address, request.Place, request.District, request.Pin, request.Email, request.BranchId);
    store.Owners.Add(owner);
    return Results.Created($"/api/owners/{owner.Id}", owner);
});

app.MapPost("/api/owner-vehicles", (CreateOwnerVehicleRequest request, WheelCareStore store) =>
{
    if (!store.Owners.Any(x => x.Id == request.OwnerId && x.BranchId == request.BranchId))
        return Results.BadRequest(new { message = "Owner does not belong to the selected branch." });
    if (!store.VehicleMasters.Any(x => x.Id == request.VehicleId))
        return Results.BadRequest(new { message = "Vehicle master record was not found." });
    if (store.OwnerVehicles.Any(x => x.BranchId == request.BranchId && x.RegistrationNumber.Equals(request.RegistrationNumber, StringComparison.OrdinalIgnoreCase)))
        return Results.Conflict(new { message = "Registration number already exists in this branch." });

    var vehicle = new OwnerVehicle(store.NextId(), request.OwnerId, request.VehicleId, request.BranchId, request.RegistrationNumber.Trim().ToUpperInvariant(), request.CurrentOdo);
    store.OwnerVehicles.Add(vehicle);
    return Results.Created($"/api/owner-vehicles/{vehicle.Id}", vehicle);
});

app.MapGet("/api/owner-vehicles/search", (string registrationNumber, long branchId, WheelCareStore store) =>
{
    var vehicle = store.OwnerVehicles.FirstOrDefault(x => x.BranchId == branchId &&
        x.RegistrationNumber.Equals(registrationNumber.Trim(), StringComparison.OrdinalIgnoreCase));
    return vehicle is null ? Results.NotFound() : Results.Ok(vehicle);
});

app.MapGet("/api/jobcards", (long branchId, string? status, WheelCareStore store) =>
    Results.Ok(store.JobCards.Where(x => x.BranchId == branchId &&
        (string.IsNullOrWhiteSpace(status) || x.Status.Equals(status, StringComparison.OrdinalIgnoreCase)))));

app.MapPost("/api/jobcards", (CreateJobCardRequest request, WheelCareStore store) =>
{
    var vehicle = store.OwnerVehicles.FirstOrDefault(x => x.Id == request.OwnerVehicleId && x.BranchId == request.BranchId);
    if (vehicle is null) return Results.BadRequest(new { message = "Vehicle does not belong to the selected branch." });
    if (request.CurrentOdo < vehicle.CurrentOdo) return Results.BadRequest(new { message = "Current ODO cannot be lower than previous ODO." });

    var card = new JobCard(store.NextId(), $"JC-{DateTime.UtcNow:yyyyMMdd}-{store.JobCards.Count + 1:0000}",
        request.BranchId, request.OwnerVehicleId, request.CurrentOdo, vehicle.CurrentOdo,
        request.CurrentOdo - vehicle.CurrentOdo, request.ServiceType, request.Services);
    store.JobCards.Add(card);
    vehicle.CurrentOdo = request.CurrentOdo;
    return Results.Created($"/api/jobcards/{card.Id}", card);
});

app.MapPost("/api/invoices", (CreateInvoiceRequest request, WheelCareStore store) =>
{
    var card = store.JobCards.FirstOrDefault(x => x.Id == request.JobCardId && x.BranchId == request.BranchId);
    if (card is null) return Results.BadRequest(new { message = "Job card was not found in the selected branch." });
    if (store.Invoices.Any(x => x.JobCardId == card.Id)) return Results.Conflict(new { message = "An invoice already exists for this job card." });

    var net = Math.Max(0, request.GrossTotal - request.Discount + request.Gst);
    if (request.PaidAmount < 0 || request.PaidAmount > net)
        return Results.BadRequest(new { message = "Paid amount must be between zero and the net total." });

    var invoice = new Invoice(store.NextId(), $"INV-{DateTime.UtcNow:yyyyMMdd}-{store.Invoices.Count + 1:0000}",
        request.BranchId, card.Id, request.GrossTotal, request.Discount, request.Gst, net, request.PaidAmount,
        net - request.PaidAmount, request.PaymentMethod);
    store.Invoices.Add(invoice);
    card.Status = "CLOSED";
    return Results.Created($"/api/invoices/{invoice.Id}", invoice);
});

app.MapGet("/api/invoices", (long branchId, WheelCareStore store) => Results.Ok(store.Invoices.Where(x => x.BranchId == branchId)));

app.MapPost("/api/invoices/{invoiceId:long}/payments", (long invoiceId, AddPaymentRequest request, WheelCareStore store) =>
{
    var invoice = store.Invoices.FirstOrDefault(x => x.Id == invoiceId && x.BranchId == request.BranchId);
    if (invoice is null) return Results.NotFound();
    if (request.Amount <= 0 || request.Amount > invoice.BalanceAmount)
        return Results.BadRequest(new { message = "Payment must be greater than zero and cannot exceed the balance." });

    var payment = new Payment(store.NextId(), invoice.Id, request.BranchId, request.Amount, request.PaymentMethod);
    store.Payments.Add(payment);
    invoice.PaidAmount += request.Amount;
    invoice.BalanceAmount = invoice.NetTotal - invoice.PaidAmount;
    return Results.Created($"/api/payments/{payment.Id}", payment);
});

app.Run();

static string NormalizeMobile(string value) => value.Trim().Replace(" ", "", StringComparison.Ordinal);

public sealed class WheelCareStore
{
    private long _nextId = 10;
    public ConcurrentDictionary<string, OtpEntry> Otps { get; } = new();
    public List<Branch> Branches { get; } = [new(1, "Main Branch", "Bengaluru", "ACTIVE")];
    public List<AppUser> Users { get; } = [];
    public List<TyreMaster> Tyres { get; } = [new(1, "Apollo", 195, 65, "R", 15, 91, "V", "195/65R15 91V")];
    public List<VehicleMaster> VehicleMasters { get; } = [new(2, "Car", "Maruti", "Swift Dzire", "LDI", "Sedan", "Diesel", 1)];
    public List<Owner> Owners { get; } = [];
    public List<OwnerVehicle> OwnerVehicles { get; } = [];
    public List<JobCard> JobCards { get; } = [];
    public List<Invoice> Invoices { get; } = [];
    public List<Payment> Payments { get; } = [];
    public long NextId() => Interlocked.Increment(ref _nextId);
}

public record OtpEntry(string Value, DateTimeOffset ExpiresAt);
public record Branch(long Id, string Name, string Place, string Status);
public record AppUser(long Id, string Name, string MobileNumber, string Role, long BranchId);
public record TyreMaster(long Id, string Brand, int Width, int AspectRatio, string Construction, int RimSize, int LoadIndex, string SpeedRating, string? DisplayName)
{
    public string FormatDisplayName() => $"{Width}/{AspectRatio}{Construction}{RimSize} {LoadIndex}{SpeedRating}";
}
public record VehicleMaster(long Id, string VehicleType, string Manufacturer, string Model, string Variant, string BodyType, string FuelType, long DefaultTyreId);
public record Owner(long Id, string Name, string PrimaryPhone, string? AlternatePhone, string Address, string Place, string District, string Pin, string? Email, long BranchId);
public sealed class OwnerVehicle(long id, long ownerId, long vehicleId, long branchId, string registrationNumber, int currentOdo)
{
    public long Id { get; } = id;
    public long OwnerId { get; } = ownerId;
    public long VehicleId { get; } = vehicleId;
    public long BranchId { get; } = branchId;
    public string RegistrationNumber { get; } = registrationNumber;
    public int CurrentOdo { get; set; } = currentOdo;
}
public sealed class JobCard(long id, string number, long branchId, long ownerVehicleId, int currentOdo, int previousOdo, int kmRun, string serviceType, string services)
{
    public long Id { get; } = id;
    public string Number { get; } = number;
    public long BranchId { get; } = branchId;
    public long OwnerVehicleId { get; } = ownerVehicleId;
    public DateTime ServiceDate { get; } = DateTime.UtcNow;
    public int CurrentOdo { get; } = currentOdo;
    public int PreviousOdo { get; } = previousOdo;
    public int KmRun { get; } = kmRun;
    public string ServiceType { get; } = serviceType;
    public string Services { get; } = services;
    public string Status { get; set; } = "OPEN";
    public DateTime CreatedDate { get; } = DateTime.UtcNow;
}
public sealed class Invoice(long id, string number, long branchId, long jobCardId, decimal grossTotal, decimal discount, decimal gst, decimal netTotal, decimal paidAmount, decimal balanceAmount, string paymentMethod)
{
    public long Id { get; } = id;
    public string Number { get; } = number;
    public long BranchId { get; } = branchId;
    public long JobCardId { get; } = jobCardId;
    public decimal GrossTotal { get; } = grossTotal;
    public decimal Discount { get; } = discount;
    public decimal Gst { get; } = gst;
    public decimal NetTotal { get; } = netTotal;
    public decimal PaidAmount { get; set; } = paidAmount;
    public decimal BalanceAmount { get; set; } = balanceAmount;
    public string PaymentMethod { get; } = paymentMethod;
    public DateTime CreatedDate { get; } = DateTime.UtcNow;
}
public record Payment(long Id, long InvoiceId, long BranchId, decimal Amount, string PaymentMethod);
public record SendOtpRequest(string MobileNumber);
public record VerifyOtpRequest(string MobileNumber, string Otp, long BranchId);
public record CreateOwnerRequest(string Name, string PrimaryPhone, string? AlternatePhone, string Address, string Place, string District, string Pin, string? Email, long BranchId);
public record CreateOwnerVehicleRequest(long OwnerId, long VehicleId, long BranchId, string RegistrationNumber, int CurrentOdo);
public record CreateJobCardRequest(long BranchId, long OwnerVehicleId, int CurrentOdo, string ServiceType, string Services);
public record CreateInvoiceRequest(long BranchId, long JobCardId, decimal GrossTotal, decimal Discount, decimal Gst, decimal PaidAmount, string PaymentMethod);
public record AddPaymentRequest(long BranchId, decimal Amount, string PaymentMethod);
