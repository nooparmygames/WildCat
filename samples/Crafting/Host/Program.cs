using WildCat.Examples.Crafting;
using WildCat.Gateway.Modules;
using WildCat.Host;

var builder = WebApplication.CreateBuilder(args);
var app = WildCatApplication.Build(builder, services => services.AddWildCatModule<CraftingModule>());
await app.RunAsync();
