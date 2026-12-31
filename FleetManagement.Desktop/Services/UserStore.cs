using Microsoft.EntityFrameworkCore;
using FleetManagement.Models;

namespace FleetManagement.Services;

public sealed class UserStore : IUserStore
{
    public async Task<User?> FindByLoginAsync(string login)
    {
        await using var database = DatabaseFactory.Create();
        return await database.Users.AsNoTracking().Include(user => user.Role)
            .SingleOrDefaultAsync(user => user.Login == login);
    }
}
