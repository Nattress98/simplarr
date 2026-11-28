# Working rules

- Follow `project_brief.md`; implement the smallest complete vertical slice at a time.
- Keep a single ASP.NET Core application project and one test project.
- Keep IPTV parsing in the backend and map provider-specific data into the common channel model.
- Never proxy, relay, or transcode streams.
- Never put real IPTV credentials or credential-bearing playlist URLs in source control, test fixtures, or logs. Live validation uses `SIGNAL_*` process environment variables.
- Add focused tests for parser behavior and run the relevant test suite before reporting completion.
