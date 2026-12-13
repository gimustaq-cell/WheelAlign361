using System.Collections.Concurrent;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));
var app = builder.Build();
app.UseCors();

var branches = new[]
{
    new Branch(1, "Main Branch", "Bengaluru", "Open"),
    new Branch(2, "Whitefield Branch", "Bengaluru", "Open"),
    new Branch(3, "Electronic City Branch", "Bengaluru", "Open")
};
var tyres = new List<Tyre> { new(1, "Apollo", 195, 65, "R", 15, 91, "V", "195/65R15 91V") };
var vehicles = new List<Vehicle> { new(1, "Car", "Maruti", "Swift Dzire", "LDI", "Sedan", "Diesel", 1) };
var owners = new List<Owner> { new(1, "Ramesh Kumar", "9876543210", "KA01AB1234", 1, 25000) };
var jobCards = new List<JobCard> { new("JC-2025-0001", "KA01AB1234", "Alignment, Balancing", "Open", 25000, "Today") };
var otpRequests = new ConcurrentDictionary<string, string>();

app.MapGet("/api/health", () => Results.Ok(new { status = "ok", service = "WheelCare API" }));
app.MapGet("/api/branches", () => Results.Ok(branches));
app.MapPost("/api/auth/send-otp", (SendOtpRequest request) =>
{
    if (string.IsNullOrWhiteSpace(request.MobileNumber)) return Results.BadRequest(new { message = "Mobile number is required." });
    otpRequests[request.MobileNumber] = "123456";
    return Results.Ok(new { message = "OTP sent", developmentOtp = "123456" });
});
app.MapPost("/api/auth/verify-otp", (VerifyOtpRequest request) =>
{
    if (!otpRequests.TryGetValue(request.MobileNumber, out var otp) || otp != request.Otp)
        return Results.Unauthorized();
    var branch = branches.FirstOrDefault(x => x.Id == request.BranchId);
    if (branch is null) return Results.BadRequest(new { message = "Select a valid branch." });
    return Results.Ok(new { token = "demo-token", user = new { id = 1, name = "Demo Supervisor", role = "Supervisor", branchId = branch.Id, branchName = branch.Name } });
});

app.MapGet("/api/dashboard", () => Results.Ok(new Dashboard(18, 7, 126500, 4, 28500, 12)));
app.MapGet("/api/tyres", () => Results.Ok(tyres));
app.MapGet("/api/vehicles", () => Results.Ok(vehicles));
app.MapGet("/api/owners", (string? search) => Results.Ok(string.IsNullOrWhiteSpace(search) ? owners : owners.Where(x => x.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || x.RegistrationNumber.Contains(search, StringComparison.OrdinalIgnoreCase))));
app.MapGet("/api/jobcards", (string? status) => Results.Ok(string.IsNullOrWhiteSpace(status) ? jobCards : jobCards.Where(x => x.Status.Equals(status, StringComparison.OrdinalIgnoreCase))));
app.MapPost("/api/jobcards", (CreateJobCardRequest request) =>
{
    var card = new JobCard($"JC-2025-{jobCards.Count + 1:0000}", request.RegistrationNumber, request.Services, "Open", request.CurrentOdo, "Today");
    jobCards.Add(card);
    return Results.Created($"/api/jobcards/{card.Number}", card);
});
app.MapGet("/api/invoices", () => Results.Ok(new[] { new Invoice("INV-2025-0001", "JC-2025-0001", "KA01AB1234", 4500, 5310, 2000, 3310, "UPI") }));

app.Run();

record Branch(int Id, string Name, string Place, string Status);
record Tyre(int Id, string Brand, int Width, int AspectRatio, string Construction, int Rim, int LoadIndex, string SpeedRating, string DisplayName);
record Vehicle(int Id, string VehicleType, string Manufacturer, string Model, string Variant, string BodyType, string FuelType, int DefaultTyreId);
record Owner(int Id, string Name, string PrimaryPhone, string RegistrationNumber, int VehicleId, int CurrentOdo);
record JobCard(string Number, string RegistrationNumber, string Services, string Status, int CurrentOdo, string ServiceDate);
record Invoice(string Number, string JobCardNumber, string RegistrationNumber, decimal GrossTotal, decimal NetTotal, decimal PaidAmount, decimal Balance, string PaymentMethod);
record Dashboard(int TodayJobCards, int OpenJobCards, decimal TodayRevenue, int DueServices, decimal Outstanding, int RepeatCustomers);
record SendOtpRequest(string MobileNumber);
record VerifyOtpRequest(string MobileNumber, string Otp, int BranchId);
record CreateJobCardRequest(string RegistrationNumber, int CurrentOdo, string Services);
