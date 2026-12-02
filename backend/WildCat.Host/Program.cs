using WildCat.Host;

var app = WildCatApplication.Build(WebApplication.CreateBuilder(args));
await app.RunAsync();
