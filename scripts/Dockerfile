FROM mcr.microsoft.com/dotnet/aspnet:10.0
# 安装 Kerberos/GSSAPI 运行库，避免程序启动时缺少 libgssapi_krb5.so.2
# HTTP/HTTPS 代理由 docker build 的预定义参数提供，仅在构建期间生效。
RUN apt-get -o Acquire::http::Timeout=30 -o Acquire::https::Timeout=30 -o APT::Update::Error-Mode=any update \
    && apt-get -o Acquire::http::Timeout=30 -o Acquire::https::Timeout=30 install -y --no-install-recommends libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/*
# Set the working directory 
WORKDIR /app
# Copy the published output to the container
COPY . .
EXPOSE 22345
# Start the application
ENTRYPOINT ["dotnet", "UzonMailService.dll"]
