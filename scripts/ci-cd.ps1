$ErrorActionPreference = "Stop"

New-Item -ItemType Directory -Force -Path "evidence" | Out-Null
$LogFile = "evidence/ci-cd-pipeline.log"
Start-Transcript -Path $LogFile -Force

try {
    Write-Host "=== SCM-50 Automated CI/CD Pipeline ===" -ForegroundColor Cyan

    # Stage 1: Verify Git commit state
    $CommitSha = (git rev-parse --short HEAD).Trim()
    $Branch = (git rev-parse --abbrev-ref HEAD).Trim()
    $ImageTag = "1.0.$CommitSha"
    Write-Host "[Stage 1 - Git] Branch: $Branch | Commit: $CommitSha | Tag: $ImageTag"

    # Stage 2: Build & Automated Verification (Stop on failure)
    Write-Host "[Stage 2 - Build & Test] Building solution..."
    dotnet build SCM-50.sln -c Release
    if ($LASTEXITCODE -ne 0) { throw "Dotnet build failed! Stopping pipeline." }

    if (Test-Path "TestRunner/TestRunner.csproj") {
        Write-Host "[Stage 2 - Build & Test] Executing automated test suite..."
        dotnet run --project TestRunner --configuration Release
        if ($LASTEXITCODE -ne 0) { throw "Automated tests failed! Stopping pipeline." }
    }

    # Stage 3: Build Docker Images
    Write-Host "[Stage 3 - Docker] Building tagged container images..."
    docker build -f ServiceB/Dockerfile -t "scm-50-service-b:$ImageTag" -t "scm-50-service-b:1.0.0" .
    if ($LASTEXITCODE -ne 0) { throw "Docker build for Service B failed!" }

    docker build -f ServiceA/Dockerfile -t "scm-50-service-a:$ImageTag" -t "scm-50-service-a:1.0.0" .
    if ($LASTEXITCODE -ne 0) { throw "Docker build for Service A failed!" }

    # Load into kind cluster if kind is being used
    if (Get-Command kind -ErrorAction SilentlyContinue) {
        $clusters = kind get clusters 2>$null
        if ($clusters -contains "scm-50") {
            Write-Host "[Stage 3.5 - Kind] Loading images into kind cluster 'scm-50'..."
            kind load docker-image "scm-50-service-b:$ImageTag" --name scm-50
            kind load docker-image "scm-50-service-a:$ImageTag" --name scm-50
        }
    }

    # Stage 4: Deploy to Kubernetes (scm-50 namespace)
    Write-Host "[Stage 4 - Kubernetes] Deploying to namespace scm-50..."
    $SecretVal = if ($env:JWT_SECRET) { $env:JWT_SECRET } else { "SCM50-Runtime-Jwt-Secret-Key-2026-Secure!" }

    kubectl apply -f k8s/namespace.yaml
    kubectl create secret generic scm-50-secrets --from-literal=JWT_SECRET="$SecretVal" -n scm-50 --dry-run=client -o yaml | kubectl apply -f -
    kubectl apply -f k8s/service-b.yaml
    kubectl apply -f k8s/service-a.yaml

    kubectl set image deployment/service-b "service-b=scm-50-service-b:$ImageTag" -n scm-50
    kubectl set image deployment/service-a "service-a=scm-50-service-a:$ImageTag" -n scm-50

    kubectl rollout status deployment/service-b -n scm-50 --timeout=90s
    kubectl rollout status deployment/service-a -n scm-50 --timeout=90s

    kubectl get pods,svc -n scm-50
    Write-Host "=== Pipeline Completed Successfully! ===" -ForegroundColor Green
}
finally {
    Stop-Transcript
}