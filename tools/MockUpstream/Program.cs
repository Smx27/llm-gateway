using MockUpstream;

var app = MockServer.Create(args.FirstOrDefault() ?? "http://127.0.0.1:5199", demo: true);
app.Run();
