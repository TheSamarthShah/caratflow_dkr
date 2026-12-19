# STAGE 1: Build (Node 26 LTS)
FROM node:26-alpine AS build
WORKDIR /app

COPY package.json package-lock.json ./
RUN npm ci

COPY . .
RUN npm run build -- --configuration=production

# STAGE 2: Serve static files via NGINX
FROM nginx:alpine
EXPOSE 80

# Copy compiled Angular output (verify 'caratflow-ui' matches outputPath in angular.json)
COPY --from=build /app/dist/caratflow-ui/browser /usr/share/nginx/html
# Template: the nginx image fills ${UI_HTTPS_PORT} at start (envsubst) and writes conf.d/default.conf.
ENV UI_HTTPS_PORT=443
COPY nginx.conf /etc/nginx/templates/default.conf.template
EXPOSE 80 443