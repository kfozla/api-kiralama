using api_kiralama.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace api_kiralama.Services;

public class EmlakTakvimLock
{
    private readonly AppDbContext _context;

    public EmlakTakvimLock(AppDbContext context)
    {
        _context = context;
    }

    public async Task LockAsync(
        int emlakId,
        CancellationToken ct = default)
    {
        var transaction = _context.Database.CurrentTransaction;

        if (transaction == null)
        {
            throw new InvalidOperationException(
                "Takvim kilidi için aktif transaction gerekli.");
        }

        var connection = _context.Database.GetDbConnection();

        await using var command = connection.CreateCommand();

        command.Transaction = transaction.GetDbTransaction();

        command.CommandText = """
                              SELECT Id
                              FROM Emlaklar
                              WHERE Id = @emlakId AND IsDeleted = 0
                              FOR UPDATE
                              """;

        var parameter = command.CreateParameter();
        parameter.ParameterName = "@emlakId";
        parameter.Value = emlakId;

        command.Parameters.Add(parameter);

        var result = await command.ExecuteScalarAsync(ct);

        if (result == null || result == DBNull.Value)
        {
            throw new ArgumentException(
                "Emlak bulunamadı.");
        }
    }
}