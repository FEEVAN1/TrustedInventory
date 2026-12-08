# Builds the PWA with the locked npm dependency set and serves it from an unprivileged nginx.
# VITE_API_URL is the API's public origin, built into the app (Railway passes service variables as build arguments, DEC-124);
# the default is the local Compose stack.
FROM node:24.11.0-alpine AS build
ARG VITE_API_URL=http://localhost:8081
ENV VITE_API_URL=$VITE_API_URL
# The footer line naming the environment (DEC-125); `none` hides it. Default: the local development wording.
ARG VITE_ENVIRONMENT_NOTICE="Synthetic development environment: billing runs against a labelled simulator and no real goods or payments are involved."
ENV VITE_ENVIRONMENT_NOTICE=$VITE_ENVIRONMENT_NOTICE
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

FROM nginxinc/nginx-unprivileged:1.29.3-alpine
ARG VITE_API_URL=http://localhost:8081
# The content security policy allows calls to this API origin only; both can be overridden at run time.
ENV API_ORIGIN=$VITE_API_URL
ENV PORT=8080
COPY deploy/web-nginx.conf.template /etc/nginx/templates/default.conf.template
COPY --from=build /web/dist /usr/share/nginx/html
EXPOSE 8080
