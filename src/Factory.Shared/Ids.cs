namespace Factory.Shared;

public static class Ids
{
    public static string NewLetterId() => Ulid.NewUlid().ToString();
    public static string NewLetterId(DateTimeOffset at) => Ulid.NewUlid(at).ToString();
}
