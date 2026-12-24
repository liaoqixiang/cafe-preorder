namespace Api.Tests.Support;

/// <summary>Base for tests that share the container. Resets the clock so no test sees another test's time.</summary>
[Collection(ApiCollection.Name)]
public abstract class ApiTest
{
    protected ApiTest(ApiFixture fixture)
    {
        Fixture = fixture;
        Factory = fixture.Factory;
        Factory.Clock.SetAuckland(new DateTime(2027, 3, 11, 8, 0, 0));
        Client = Factory.CreateClient();
    }

    protected ApiFixture Fixture { get; }
    protected ApiFactory Factory { get; }
    protected HttpClient Client { get; }
}
