using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion.Internal;
using Submission.Api;
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<RabbitMQPublisher>();

// 1. ĐỌC CHUỖI KẾT NỐI: Lấy chuổi kết nối từ appsettings.json 
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");

// 2.ĐĂNG KÍ DATABSE: Cấu hình cho Entity Framework Core dùng MySQL
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)));


var app = builder.Build();

// 3. KHỞI TẠO DATABSE VÀ SEED DATA (Chạy 1 lần khi app khởi động)
using (var scope = app.Services.CreateScope())
{
    //Lấy service DbContext ra để sử dụng
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    //Tự động tạo Database và các bảng nếu chưa tồn tại (Dựa trên các class Entity)
    db.Database.EnsureCreated();

    if (!db.Students.Any())
    {
        db.Students.AddRange(
            new Student { Id = "SV001", FullName = "Nguyen Van A"},
            new Student { Id = "SV002", FullName = "Tran Thi B"}
        );
    }

    //Nếu bảng Assignments đang trống (chưa có dữ liệu) thì thêm dữ liệu mẫu
    if (!db.Assignments.Any())
    {
        db.Assignments.AddRange(
            new Assignment { Title = "Bài tập 1: Cài đặt mội trường", Description = "Cài đặt .NET 10 và VS Code", IsOpen = true},
            new Assignment { Title = "Bài tập 2: REST API cơ bản", Description = "Viết API CRUD", IsOpen = true },
            new Assignment { Title = "Bài tập 3: SignalR", Description = "Làm quen với Real-time", IsOpen = false }
        );
        
    }
    db.SaveChanges(); //Lưu thay đổi vào Database
}

// 4. API ENDPOINT: Định nghĩa route GET  /api/assignments
app.MapGet("/", () => Results.Ok(new { 
    message = "Chào mừng đến với EduSubmit API",
    version = "1.0",
    endpoints = new[] { "/api/assignments" } 
}));

app.MapGet("/api/assignments", async (AppDbContext db) =>
{
    //Truy vấn Database lấy danh sách bài tập, chiếu (select) sang dang DTC để trả về
    var assignments = await db.Assignments
        .Select(a => new AssignmentDto(a.Id, a.Title, a.Description, a.IsOpen))
        .ToListAsync(); // Thực thi truy vấn bất đồng bộ
    
    return Results.Ok(assignments); //Trả về HTTP 200 OK kèm danh sách JSON
});

app.MapPost("/assignments/{id}/submissions", async (int id, CreateSubmissionRequest request, AppDbContext db,
RabbitMQPublisher publisher) =>
{
   // 1. Kiểm tra bài tập có tồn tại và đang mở không
   var assignment = await db.Assignments.FindAsync(id);
   if (assignment == null) return Results.NotFound(new { message = "Không tìm thấy bài tập."});
   if (!assignment.IsOpen) return Results.BadRequest(new {message = "Bài tập đã đóng"});

   // 2. Kiểm tra sinh viên có tồn tại hay không
   var studentExit = await db.Students.AnyAsync(s => s.Id == request.StudentId);
   if (!studentExit) return Results.BadRequest(new {message = "Mã sinh viên không tồn tại. "});

   // 3. Tạo bài nộp mới
   var submission = new StudentSubmission
   {
       Id = Guid.NewGuid(),
       AssignmentId = id,
       StudentId = request.StudentId,
       RepositoryUrl = request.RepositoryUrl,
       Status = "Queued", //Đổi trạng thái thành "Đang xếp hàng chờ chấm
       SubmittedAt = DateTimeOffset.UtcNow
   };

   db.Submissions.Add(submission);
   await db.SaveChangesAsync();

   // GỬI MESSAGE VÀO RABBITMQ Ở ĐÂY
   await publisher.PublishGradingRequestAsync(submission.Id);

   // 4. Trả về thông tin bài nộp vừa tạo
   var dto = new SubmissionDto(submission.Id, submission.AssignmentId, submission.StudentId, submission.RepositoryUrl, 
   submission.Status, submission.Grade, 
   submission.Feedback, submission.SubmittedAt);
   return Results.Created($"/submissions/{submission.Id}", dto);
});

// API 1: Lấy chi tiết một bài nộp theo ID
app.MapGet("/submissions/{id:guid}", async (Guid id, AppDbContext db) =>
{
    var sub = await db.Submissions.FindAsync(id);
    if (sub == null) return Results.NotFound(new {message = "Không tìm thấy bài nộp."});

    var dto = new SubmissionDto(sub.Id, sub.AssignmentId, sub.StudentId, sub.RepositoryUrl, 
    sub.Status, sub.Grade, sub.Feedback, sub.SubmittedAt);
    return Results.Ok(dto);
});

// API 2: Lấy danh sách bài nộp của một sinh viên
app.MapGet("/students/{studentId}/submissions", async (string studentId, AppDbContext db) =>
{
    var submissions = await db.Submissions
        .Where(s => s.StudentId == studentId)
        .Select(s => new SubmissionDto(s.Id, s.AssignmentId, s.StudentId, s.RepositoryUrl, s.Status, s.Grade, s.Feedback, s.SubmittedAt))
        .ToListAsync();
        
    return Results.Ok(submissions);
});

app.Run();

// ====================================
// Các định nghĩa class
// ====================================

//Class Entity: Đại diện cho bảng 'Assignments' trong Database


//Class Entity: Đại diện cho bảng 'Asignments' trong Database
public class Assignment
{
    public int Id { get; set; } //Khóa chính, tự động tăng
    public string Title {get; set;} = string.Empty;
    public string Description {get;set;} = string.Empty;
    public bool IsOpen { get; set;}
}

//Class DbContext: Cầu nối giữa code C# và Databse
public class AppDbContext: DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options): base(options) { }

    //Đại diện cho bảng Asignments trong cơ sở dữ liệu
    public DbSet<Assignment> Assignments => Set<Assignment>();

    public DbSet<Student> Students => Set<Student>();
    public DbSet<StudentSubmission> Submissions => Set<StudentSubmission>();

    //Cấu hình khóa ngoại
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<StudentSubmission>()
            .HasOne<Assignment>()
            .WithMany()
            .HasForeignKey(s => s.AssignmentId);

        modelBuilder.Entity<StudentSubmission>()
            .HasOne<Student>()
            .WithMany()
            .HasForeignKey(s => s.StudentId);
    }
}

public class Student
{
    public string Id {get;set;} = string.Empty;
    public string FullName {get; set;} = string.Empty;
}

public class StudentSubmission
{
    public Guid Id {get;set;} //Khóa chính dạng Guid
    public int AssignmentId { get; set;} //Khóa ngoại trở đến bài tập
    public string StudentId {get; set;} = string.Empty; //Khóa ngoại trỏ đến sinh viên
    public string RepositoryUrl {get;set;} = string.Empty;
    public string Status {get;set;} = "Submitted"; //Submitted, Queued, Grading, Comleted
    public double? Grade {get;set;}//Điểm số (null nghĩa là chưa chấm)
    public string? Feedback { get;set;} //Nhận xét
    public DateTimeOffset SubmittedAt { get; set;} = DateTimeOffset.UtcNow;
}



//Record DTO: Định dang dữ liệu trả về cho Client (ẩn các trường không cần thiết)
public record AssignmentDto(int Id, string Title, string Description, bool Isopen);
public record CreateSubmissionRequest(string StudentId, string RepositoryUrl);
public record SubmissionDto(Guid Id, int AssignmentId, string StudentId, string RepositoryUrl, 
                            string Status, double? Grade, string? Feedback, DateTimeOffset SubmittedAt);