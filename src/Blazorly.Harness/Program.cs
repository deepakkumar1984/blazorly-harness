using Blazorly.Harness;

// Thin entry: everything lives in UiHost so the packaged `blazorly` launcher can
// boot the same API + React SPA host (`blazorly serve`) without duplicating the host.

return await UiHost.RunAsync(args);
