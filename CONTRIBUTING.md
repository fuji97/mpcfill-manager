# Contributing

Use .NET SDK 10.0.400 and run `dotnet build MpcOrderManager.slnx` plus `dotnet test MpcOrderManager.slnx` before submitting changes. Keep Models and Services UI-free because they are compiled by `MpcOrderManager.Core`.

Set `MPCFILL_TEST_CORPUS` to a local directory of real order XML files to run corpus coverage; those tests otherwise skip.
