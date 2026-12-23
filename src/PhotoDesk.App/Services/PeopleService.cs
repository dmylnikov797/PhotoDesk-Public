using PhotoDesk.Core.Library;

namespace PhotoDesk.Services;

public static class PeopleService
{
    public static Task<List<PersonInfo>> GetPeopleAsync() =>
        AppServices.Library is { HasData: true, Db: { } db } ? Task.Run(db.GetPeopleOverview) : Task.FromResult(new List<PersonInfo>());
}
