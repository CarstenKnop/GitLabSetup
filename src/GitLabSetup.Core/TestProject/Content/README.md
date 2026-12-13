# GitLab Setup test project

This project was put here by **GitLab Setup** to show that the GitLab on this computer
works as a whole. Nothing depends on it. Remove it from GitLab Setup ("Remove the test
project") or delete it like any other project.

## What is in it

| Folder | What |
|--------|------|
| `src/Greeter` | A small library, published as the NuGet package `Demo.Greeter` |
| `src/DemoApp` | A Windows application (WPF) that uses the library |
| `tests/Greeter.Tests` | Tests of the library |
| `site` | A one-page website for GitLab Pages |
| `Dockerfile` | An image that serves the website |
| `.gitlab-ci.yml` | The pipeline |

## What the pipeline proves

| Job | Part of GitLab it uses |
|-----|------------------------|
| `tests` | The CI runner |
| `variable` | CI/CD variables, kept encrypted by GitLab |
| `library` | The package registry: the library is published as a NuGet package |
| `app` | The package registry: the application is built with the library taken from it, then uploaded as a download |
| `container` | The container registry |
| `pages` | GitLab Pages |
| `release` | The Releases page, with the download attached |

Every run publishes version `1.0.<number of the pipeline>`.

## Where to look

- **Build > Pipelines** - the runs
- **Deploy > Releases** - the versions, each with the application as a zip file
- **Deploy > Package registry** - the NuGet package and the application
- **Deploy > Container registry** - the image
- **Deploy > Pages** - the address of the website

## Working on it

On a computer with the .NET SDK the application builds straight from the sources; the
library is then used as a project, not as a package:

```
dotnet run --project src/DemoApp
```

The pipeline needs one CI/CD variable, `DEMO_SECRET`, with any value of eight characters or
more. GitLab Setup creates it together with the project.
