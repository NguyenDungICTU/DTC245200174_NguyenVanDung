using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using RabbitMQ.Client;

namespace Submission.Api;
public class RabbitMQPublisher
{
    private readonly string _hostname = "127.0.0.1";

    public async Task PublishGradingRequestAsync(Guid submissionId)
    {
        var factory = new ConnectionFactory { HostName = _hostname,
        UserName = "edusubmit", 
        Password = "edusubmit123" 
    };
    

    //Tạo kết nối bất đồng bộ
    await using var connection = await factory.CreateConnectionAsync();
    await using var channel = await connection.CreateChannelAsync();

    //Khai báo Queue (nếu chưa có thì nó tự tạo)
    await channel.QueueDeclareAsync(
        queue: "grading_queue",
        durable: true, //Lưu lại trên đia không mất khi restart,
        exclusive: false,
        autoDelete: false,
        arguments:null);

    //Nội dung tin nhắn gửi đi (chỉ cần gửi ID bài nộp)
    var message = JsonSerializer.Serialize(new {SubmissionId = submissionId});  
    var body = Encoding.UTF8.GetBytes(message);

    // Gửi tin nhắn vào Queue
    await channel.BasicPublishAsync(
        exchange: string.Empty,
        routingKey: "grading_queue",
        body: body
    );

    Console.WriteLine($"[API] Đã gửi yêu cầu chấm bài cho Submission: {submissionId} vào RabbitMQ.");
    }
};