pipeline {
    agent any
    environment {
        NAMESPACE = 'scm-50'
        JWT_SECRET = credentials('scm-50-jwt-secret')
    }
    stages {
        stage('Checkout & Tag') {
            steps {
                script {
                    env.GIT_SHORT = sh(script: 'git rev-parse --short HEAD', returnStdout: true).trim()
                    env.IMAGE_TAG = "1.0.${env.GIT_SHORT}"
                }
            }
        }
        stage('Build & Test') {
            steps {
                sh 'dotnet build SCM-50.sln -c Release'
                sh 'dotnet run --project TestRunner --configuration Release'
            }
        }
        stage('Build Docker Images') {
            steps {
                sh "docker build -f ServiceB/Dockerfile -t scm-50-service-b:${env.IMAGE_TAG} ."
                sh "docker build -f ServiceA/Dockerfile -t scm-50-service-a:${env.IMAGE_TAG} ."
            }
        }
        stage('Deploy to Kubernetes') {
            steps {
                sh 'kubectl apply -f k8s/namespace.yaml'
                sh 'kubectl create secret generic scm-50-secrets --from-literal=JWT_SECRET="$JWT_SECRET" -n scm-50 --dry-run=client -o yaml | kubectl apply -f -'
                sh 'kubectl apply -f k8s/service-b.yaml'
                sh 'kubectl apply -f k8s/service-a.yaml'
                sh "kubectl set image deployment/service-b service-b=scm-50-service-b:${env.IMAGE_TAG} -n scm-50"
                sh "kubectl set image deployment/service-a service-a=scm-50-service-a:${env.IMAGE_TAG} -n scm-50"
                sh 'kubectl rollout status deployment/service-b -n scm-50 --timeout=90s'
                sh 'kubectl rollout status deployment/service-a -n scm-50 --timeout=90s'
            }
        }
    }
}